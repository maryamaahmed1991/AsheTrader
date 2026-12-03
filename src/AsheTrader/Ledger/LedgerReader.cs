using AsheTrader.Core.Ledger;

namespace AsheTrader.Ledger;

/// <summary>One detached IPC call per Step. Incomplete character families retain their prior state.</summary>
internal sealed class LedgerReader
{
    private Queue<ulong>? characters;
    private readonly Queue<(ulong Id, bool Retainer)> owners = new();
    private readonly Dictionary<ulong, LedgerBucket[]> prior;
    private readonly List<LedgerBucket> family = [], results = [];
    private ulong current;
    private string label = "";
    private bool familyFailed;
    internal bool Complete { get; private set; }
    internal string Error { get; private set; } = "";
    internal List<string> Warnings { get; } = [];
    internal IReadOnlyList<LedgerBucket> Results => results;
    internal LedgerReader(IEnumerable<LedgerBucket> previous) => prior = previous.GroupBy(b => b.CharacterId).ToDictionary(g => g.Key, g => g.ToArray());

    internal void Step()
    {
        if (Complete) return;
        try
        {
            if (characters == null)
            {
                if (!Plugin.PluginInterface.GetIpcSubscriber<bool>("AllaganTools.IsInitialized").InvokeFunc())
                    throw new InvalidOperationException("Allagan Tools is not ready.");
                // The roster IPC is read on the following step, independently of initialization.
                characters = new(); current = ulong.MaxValue; return;
            }
            if (current == ulong.MaxValue)
            {
                var ids = Plugin.PluginInterface.GetIpcSubscriber<List<ulong>>("AutoRetainer.GetRegisteredCIDs").InvokeFunc();
                if (ids == null || ids.Count > 1000) throw new InvalidDataException("AutoRetainer's character roster is unavailable.");
                characters = new(ids.Where(id => id != 0).Distinct()); current = 0;
                foreach (var missing in prior.Keys.Except(characters))
                { results.AddRange(prior[missing]); Warnings.Add($"Previously tracked character {missing} is absent from AutoRetainer; its balance is retained."); }
                return;
            }
            if (owners.TryDequeue(out var owner))
            {
                try
                {
                    var raw = Plugin.PluginInterface.GetIpcSubscriber<ulong, HashSet<ulong[]>>("AllaganTools.GetCharacterItems").InvokeFunc(owner.Id);
                    var parsed = LedgerCacheParser.Read(owner.Id, current, label, raw ?? throw new InvalidDataException("Missing cache."), owner.Retainer);
                    family.AddRange(parsed);
                }
                catch { familyFailed = true; }
                return;
            }
            if (current != 0)
            {
                var old = prior.GetValueOrDefault(current) ?? [];
                var keys = family.Select(b => b.Id).ToHashSet();
                if (old.Any(b => !keys.Contains(b.Id))) familyFailed = true;
                if (familyFailed)
                { results.AddRange(old); Warnings.Add($"{label}: incomplete cache; previous balances retained (or not yet tracked)."); }
                else results.AddRange(family);
                family.Clear(); current = 0; familyFailed = false;
            }
            if (!characters.TryDequeue(out current)) { Complete = true; return; }
            label = $"Character {current}";
            try
            {
                var data = Plugin.PluginInterface.GetIpcSubscriber<ulong, CharacterData?>("AutoRetainer.GetOfflineCharacterData").InvokeFunc(current);
                if (data?.CID != current || data.RetainerData == null || data.RetainerData.Count > 10)
                    throw new InvalidDataException("Missing retainer roster.");
                label = $"{data.Name}@{data.World}";
                if (label.Length > 160) label = label[..160];
                owners.Enqueue((current, false));
                foreach (var id in data.RetainerData.Select(r => r.RetainerID).Distinct())
                { if (id == 0 || id == current) { familyFailed = true; continue; } owners.Enqueue((id, true)); }
            }
            catch { familyFailed = true; }
        }
        catch (Exception ex) { Error = ex.Message; Complete = true; }
    }
    private sealed class CharacterData
    {
        public ulong CID { get; set; }
        public string Name { get; set; } = "";
        public string World { get; set; } = "";
        public List<RetainerData>? RetainerData { get; set; }
    }
    private sealed class RetainerData { public ulong RetainerID { get; set; } }
}
