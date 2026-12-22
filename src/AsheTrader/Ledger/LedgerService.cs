using AsheTrader.Core.Ledger;
using Dalamud.Game;
using Lumina.Excel.Sheets;

namespace AsheTrader.Ledger;

internal sealed class LedgerService : IDisposable
{
    private readonly Plugin plugin;
    private readonly LedgerArchive archive;
    private readonly Task<Dictionary<Guid, LedgerBook>> loading;
    private Task? writing;
    private LedgerBatch? pending;
    private LedgerReader? reader;
    private LedgerBucket[]? candidate;
    private bool loaded, failed;
    private long nextRead, stepAt;
    private Dictionary<Guid, LedgerBook> books = [];
    private readonly Dictionary<uint, LedgerItemInfo> items = [];
    private LedgerPriceItem[]? priceCatalogue;
    private HashSet<uint>? treasures;
    internal int Revision { get; private set; }
    internal string Status { get; private set; } = "Loading local ledger history…";
    internal string Error { get; private set; } = "";
    internal string[] Warnings { get; private set; } = [];
    internal DateTimeOffset? LastRead { get; private set; }
    internal bool Ready => loaded && !failed;
    internal bool Saving => writing != null;
    internal IReadOnlyDictionary<Guid, LedgerBook> Books => books;
    internal LedgerService(Plugin plugin)
    {
        this.plugin = plugin;
        archive = new(Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "ledger"));
        loading = Task.Run(archive.Load);
    }
    internal long Sequence(Guid source) => books.GetValueOrDefault(source)?.Sequence ?? 0;
    internal LedgerBatch? Batch(long sequence)
    {
        var history = books.GetValueOrDefault(plugin.Config.Workflow.PeerId)?.Batches;
        return history != null && sequence > 0 && sequence <= history.Count ? history[(int)sequence - 1] : null;
    }
    internal void Refresh() => nextRead = 0;
    internal void Update()
    {
        try
        {
            if (failed) return;
            if (!loaded)
            {
                if (!loading.IsCompleted) return;
                books = loading.GetAwaiter().GetResult(); loaded = true; Revision++;
            }
            if (writing != null)
            {
                if (!writing.IsCompleted) return;
                writing.GetAwaiter().GetResult();
                books[pending!.Source].Apply(pending); pending = null; writing = null; Revision++;
            }
            if (!plugin.Config.Ledger.Enabled) { reader = null; candidate = null; Status = "Recording paused. Existing history is preserved."; return; }
            var now = Environment.TickCount64;
            if (reader == null && now >= nextRead)
            {
                if (!books.TryGetValue(plugin.Config.Workflow.PeerId, out var book)) books[plugin.Config.Workflow.PeerId] = book = new(plugin.Config.Workflow.PeerId);
                reader = new(book.Buckets); Status = "Reading cached character and retainer balances…";
            }
            if (reader == null || now < stepAt) return;
            // Each step issues at most one IPC on the framework thread. Keep the
            // slower cadence during gameplay jobs. Preserve both full stability reads.
            var active = plugin.Workflow.Busy || plugin.FuelQueue.HasUnfinishedRun || plugin.Fuel.Active
                || plugin.Utilities.HasUnfinishedRun || plugin.Listings?.Busy == true;
            stepAt = now + (active ? 20 : 8);
            reader.Step();
            if (!reader.Complete) return;
            var completed = reader; reader = null; nextRead = now + 60_000;
            Warnings = completed.Warnings.ToArray(); Revision++;
            if (completed.Error.Length > 0) { candidate = null; Status = completed.Error + " Retrying in one minute; balances retained."; return; }
            if (completed.Results.Count == 0) { Status = "Waiting for complete Allagan Tools caches from AutoRetainer characters."; return; }
            // Two complete reads must agree. This avoids recording intermediate bag /
            // retainer updates as earnings while an item is moving between containers.
            if (candidate == null)
            {
                candidate = completed.Results.ToArray(); nextRead = now + 2000;
                Status = "Checking that cached balances have settled…"; return;
            }
            var stable = SameSnapshot(candidate, completed.Results); candidate = null;
            if (!stable) { nextRead = now + 10_000; Status = "Inventory caches are changing; retrying after they settle."; return; }
            LastRead = DateTimeOffset.UtcNow;
            var local = books[plugin.Config.Workflow.PeerId];
            var evidence = plugin.Workflow.TradeHistory.Records.SelectMany(r => r.Movements);
            if (plugin.Workflow.Run is { } run && !plugin.Workflow.TradeHistory.Records.Any(r => r.Id == run.RunId))
                evidence = evidence.Concat(Workflow.TradeHistoryProjection.Create(run).Movements);
            var since = local.Batches.FirstOrDefault()?.At ?? LastRead.Value;
            var movements = evidence.Where(m => m.At.HasValue && m.At >= since).Select(m => new LedgerTransfer(m.OperationId, m.ItemId,
                m.HighQuality, m.Sender, m.Receiver, m.Quantity, m.At!.Value));
            var batch = local.Prepare(plugin.Config.Workflow.PeerName, LastRead.Value, completed.Results, movements);
            if (batch != null) Save(batch);
            Status = $"Cache read at {LastRead.Value.ToLocalTime():t} · {completed.Results.Select(b => b.CharacterId).Distinct().Count()} characters";
        }
        catch (Exception ex)
        {
            failed = true; Error = "Ledger stopped recording to preserve its history: " + ex.Message;
            Plugin.Log.Warning(ex, "Ledger update failed; gameplay is unaffected");
        }
    }
    private static bool SameSnapshot(IReadOnlyList<LedgerBucket> first, IReadOnlyList<LedgerBucket> second)
    {
        if (first.Count != second.Count) return false;
        var map = first.ToDictionary(b => b.Id);
        return second.All(b => map.TryGetValue(b.Id, out var old) && old.Coverage == b.Coverage
            && (old.Items.AsSpan().SequenceEqual(b.Items) || old.Items.OrderBy(i => i.ItemId).ThenBy(i => i.HighQuality)
                .SequenceEqual(b.Items.OrderBy(i => i.ItemId).ThenBy(i => i.HighQuality))));
    }
    private void Save(LedgerBatch batch)
    {
        if (writing != null) throw new InvalidOperationException("Ledger already has a pending write.");
        if (!books.TryGetValue(batch.Source, out var book)) books[batch.Source] = book = new(batch.Source);
        book.ValidateNext(batch); pending = batch;
        writing = Task.Run(() => archive.Append(batch));
    }
    internal bool Receive(LedgerBatch batch)
    {
        if (!Ready || Saving) return false;
        if (batch.Sequence <= Sequence(batch.Source)) return true;
        Save(batch); return true;
    }
    internal LedgerItemInfo Item(uint id)
    {
        if (items.TryGetValue(id, out var info)) return info;
        // Identify the finite salvage family by stable English sheet data, while displaying
        // the user's localized item names. No market API or hard-coded sale prices.
        treasures ??= Plugin.DataManager.GetExcelSheet<Item>(ClientLanguage.English)
            .Where(row => row.Name.ToString().Contains("Salvaged", StringComparison.OrdinalIgnoreCase)
                && row.ItemSearchCategory.RowId == 0 && row.PriceLow > 0)
            .Select(row => row.RowId).ToHashSet();
        var item = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(id);
        info = new(item?.Name.ToString() ?? $"Item {id}", item?.Icon ?? 0, item?.PriceLow ?? 0,
            treasures.Contains(id) ? "Salvage" : "");
        items[id] = info; return info;
    }
    internal LedgerPriceItem[] PriceItems(string query)
    {
        priceCatalogue ??= Plugin.DataManager.GetExcelSheet<Item>()
            .Where(item => item.RowId > 1 && !item.Name.IsEmpty)
            .Select(item => new LedgerPriceItem(item.RowId, item.Name.ToString())).ToArray();
        return LedgerValuation.ResolveItems(priceCatalogue, query);
    }
    public void Dispose()
    {
        // Complete an already accepted immutable write on unload. No native game work runs here.
        try { writing?.GetAwaiter().GetResult(); } catch (Exception ex) { Plugin.Log.Warning(ex, "Ledger write failed during unload"); }
    }
}
