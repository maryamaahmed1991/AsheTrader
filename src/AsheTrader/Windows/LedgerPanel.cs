using System.Numerics;
using AsheTrader.Core.Ledger;
using AsheTrader.Core.Search;
using AsheTrader.Core.Ui;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed class LedgerPanel(Plugin plugin)
{
    internal const string Help = "The Ledger reads Allagan Tools caches once a minute, without logging characters in. Opening stock and newly discovered storage are baselines, not earnings. Changes are dated when detected, not when they happened in game. Gil and item changes remain unclassified unless evidence exists. Confirmed Ashe's Trader movements between both tracked accounts are excluded from combined gains/losses when both observations are available. Other internal movements still cancel in net totals after both caches update. Offline or missing storage keeps its last balance. Treasure value uses NPC sale prices; it is not additional gil income. Saved lists only filter the view and never reset recording. Watched items values the selected list's net changes at your saved gil-per-unit prices; this estimate is separate from actual gil, treasure holdings, and store prices.";
    private DateOnly date = DateOnly.FromDateTime(DateTime.Now);
    private string dateText = DateTime.Now.ToString("yyyy-MM-dd"), dateError = "";
    private List<SavedItemSearch>? listDrafts;
    private Dictionary<Guid, Dictionary<uint, long>> priceDrafts = [];
    private readonly Dictionary<(Guid List, uint Item), string> priceInputs = [];
    private readonly HashSet<(Guid List, uint Item)> invalidPrices = [];
    private LedgerPriceItem[] priceItems = [];
    private string? priceQuery;
    private string priceQueryError = "", listDraftError = "";
    private Guid? priceList;
    private int pricePage;
    private LedgerValuationSummary watchedValue = new(BigInteger.Zero, 0, 0);
    private Guid? editingList;
    private string customDraftQuery = "";
    private bool showListEditor;
    private bool listDraftsValid;
    private int page, historyPage, sort;
    private readonly record struct PeriodKey(DateOnly Date, bool Monthly, Guid? Source, Guid Local, Guid? Remote, long LocalSequence, long RemoteSequence);
    private PeriodKey? periodKey;
    private (Guid? List, string Query, int Sort)? filterKey;
    private LedgerRow[] rows = [], filtered = [], treasureRows = [];
    private LedgerBatch[] batches = [], periodBatches = [];
    private LedgerHistoryView history = new([]);
    private LedgerRow? gil, detailRow;
    private LedgerRow[]? detailSource;
    private long heldValue, netValue, baselineValue;
    private LedgerKey? selected, detailSelection;
    private LedgerBatch? selectedBatch;
    private string overlap = "";
    private static readonly string[] Tabs = ["Overview", "Items", "Treasures"];
    private static readonly string[] Periods = ["Daily", "Monthly"];
    private static readonly string[] Sorts = ["Largest change", "Largest holding", "Item name"];

    internal void Draw()
    {
        if (ImGui.BeginChild("LedgerContent", Vector2.Zero))
        {
            var service = plugin.Ledger; var p = plugin.Config.Ledger;
            DrawControls();
            if (service.Error.Length > 0) UiTone.Wrapped(TraderStyle.Danger, service.Error);
            if (!service.Ready) { TraderStyle.EmptyState("Ledger history", service.Error.Length > 0 ? "History has not been overwritten. Inspect the ledger folder and reload the plugin after resolving the error." : service.Status); }
            else
            {
                Rebuild();
                if (overlap.Length > 0) UiTone.Wrapped(TraderStyle.Gold, overlap);
                if (batches.Length == 0) TraderStyle.EmptyState("Your ledger starts here", "Complete cached character and retainer balances become opening stock. Leave Allagan Tools and AutoRetainer enabled; no character visits are needed.");
                else
                {
                    DrawOverview();
                    var tab = p.Tab;
                    if (TraderStyle.BeginSurface("LedgerActivity"))
                    {
                        if (TraderStyle.Tabs("LedgerSections", Tabs, ref tab)) { p.Tab = tab; page = 0; plugin.Save(); }
                        if (tab == 0) DrawHistory();
                        else DrawItems(tab == 2);
                    }
                    TraderStyle.EndSurface();
                }
            }
            ImGui.Spacing(); ImGui.Separator();
            TraderStyle.StatusLine(service.Status, service.Warnings.Length > 0 ? TraderStyle.Gold : TraderStyle.Muted, UiIcon.Clock);
            if (ImGui.CollapsingHeader("Sources & recording"))
            {
                var enabled = p.Enabled;
                if (TraderStyle.Toggle("Record this client's balances", ref enabled)) { p.Enabled = enabled; plugin.Save(); }
                TraderStyle.NextAction(130);
                if (TraderStyle.SecondaryButton("Read caches now")) plugin.QueueAction(service.Refresh);
                ImGui.TextWrapped(plugin.Workflow.LedgerSyncStatus);
                TraderStyle.Help("LedgerSourcesHelp", "Sources & recording", "History stays on your own paired clients. Update both to this version for synchronization. Friends and stores cannot read this ledger. Cache retrieval time is not the last time each inventory was seen in-game. Stale caches can temporarily skew combined balances. Paused recording keeps history; changes while paused are detected when recording resumes.");
                foreach (var book in service.Books.Values)
                    ImGui.TextWrapped($"{book.Batches.LastOrDefault()?.Name ?? "This client"}: {book.Sequence:N0} observations; latest change {book.LastAt?.ToLocalTime():g}");
                foreach (var warning in service.Warnings.Take(100)) UiTone.Wrapped(TraderStyle.Gold, warning);
            }
        }
        ImGui.EndChild();
    }
    internal float PeriodSelectorWidth => TraderStyle.SegmentedWidth(Periods);
    internal void DrawPeriodSelector()
    {
        var p = plugin.Config.Ledger; var period = p.Monthly ? 1 : 0;
        if (TraderStyle.Segmented("LedgerPeriod", Periods, ref period)) { p.Monthly = period == 1; page = historyPage = 0; plugin.Save(); }
    }
    private void DrawControls()
    {
        var p = plugin.Config.Ledger;
        ImGui.BeginGroup();
        ImGui.BeginDisabled(date <= new DateOnly(2020, 1, 1));
        if (TraderStyle.SecondaryButton("<##LedgerPrevious", new(32, 0))) MoveDate(-1);
        TraderStyle.Tooltip(p.Monthly ? "Previous month" : "Previous day");
        ImGui.EndDisabled(); ImGui.SameLine();
        if (TraderStyle.SecondaryButton((p.Monthly ? date.ToString("MMMM yyyy") : date.ToString("MMM d, yyyy")) + "##LedgerDatePicker"))
            ImGui.OpenPopup("LedgerDatePicker");
        TraderStyle.Tooltip("Choose a date");
        ImGui.SameLine(); ImGui.BeginDisabled(p.Monthly ? date.Year == DateTime.Now.Year && date.Month == DateTime.Now.Month : date == DateOnly.FromDateTime(DateTime.Now));
        if (TraderStyle.SecondaryButton(">##LedgerNext", new(32, 0))) MoveDate(1);
        TraderStyle.Tooltip(p.Monthly ? "Next month" : "Next day");
        ImGui.EndDisabled();
        if (ImGui.BeginPopup("LedgerDatePicker"))
        {
            TraderStyle.Guide("Choose a date", "Enter YYYY-MM-DD and press Enter. Monthly view uses that date's month. Dates are local to this PC: " + TimeZoneInfo.Local.StandardName + ".");
            ImGui.SetNextItemWidth(TraderStyle.Px(225));
            if (ImGui.InputText("##LedgerDate", ref dateText, 10, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                if (DateOnly.TryParseExact(dateText, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var next) && next.Year >= 2020 && next <= DateOnly.FromDateTime(DateTime.Now))
                { date = next; dateError = ""; page = historyPage = 0; ImGui.CloseCurrentPopup(); }
                else dateError = "Enter a date as YYYY-MM-DD, between 2020 and today.";
            }
            if (dateError.Length > 0) UiTone.Wrapped(TraderStyle.Gold, dateError);
            if (TraderStyle.SecondaryButton(p.Monthly ? "This month" : "Today"))
            { date = DateOnly.FromDateTime(DateTime.Now); dateText = date.ToString("yyyy-MM-dd"); dateError = ""; page = historyPage = 0; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
        ImGui.EndGroup();
        TraderStyle.NextAction(260); ImGui.SetNextItemWidth(Math.Min(TraderStyle.Px(300), ImGui.GetContentRegionAvail().X));
        var current = p.SelectedSource.HasValue ? SourceName(p.SelectedSource.Value) : "All tracked accounts";
        if (ImGui.BeginCombo("##LedgerAccounts", current))
        {
            if (ImGui.Selectable("All tracked accounts", !p.SelectedSource.HasValue)) { p.SelectedSource = null; plugin.Save(); }
            foreach (var source in AllowedSources()) if (ImGui.Selectable(SourceName(source), p.SelectedSource == source)) { p.SelectedSource = source; plugin.Save(); }
            ImGui.EndCombo();
        }
        TraderStyle.Tooltip("Account scope · " + current);
        ImGui.Dummy(new(0, TraderStyle.Px(8)));
    }
    private IEnumerable<Guid> AllowedSources()
    {
        yield return plugin.Config.Workflow.PeerId;
        if (plugin.Config.Workflow.ExpectedRemotePeerId is { } other && other != plugin.Config.Workflow.PeerId) yield return other;
    }
    private string SourceName(Guid id) => id == plugin.Config.Workflow.PeerId ? "This account · " + plugin.Config.Workflow.PeerName
        : "Paired account · " + (plugin.Ledger.Books.GetValueOrDefault(id)?.Batches.LastOrDefault()?.Name ?? "No history yet");
    private void MoveDate(int delta)
    {
        var next = plugin.Config.Ledger.Monthly ? date.AddMonths(delta) : date.AddDays(delta);
        date = next < new DateOnly(2020, 1, 1) ? new(2020, 1, 1) : next > DateOnly.FromDateTime(DateTime.Now) ? DateOnly.FromDateTime(DateTime.Now) : next;
        dateText = date.ToString("yyyy-MM-dd"); dateError = ""; page = historyPage = 0;
    }
    private void Rebuild()
    {
        var p = plugin.Config.Ledger;
        var local = plugin.Config.Workflow.PeerId;
        var remote = plugin.Config.Workflow.ExpectedRemotePeerId;
        // The ledger also updates status while settling a cache read. Only an
        // appended observation can change a source's balances.
        var period = new PeriodKey(date, p.Monthly, p.SelectedSource, local, remote,
            p.SelectedSource == null || p.SelectedSource == local ? plugin.Ledger.Sequence(local) : 0,
            remote is { } id && (p.SelectedSource == null || p.SelectedSource == id) ? plugin.Ledger.Sequence(id) : 0);
        if (periodKey != period)
        {
            RebuildPeriod();
            periodKey = period;
            filterKey = null;
        }
        var filter = (p.SelectedList, p.Query, sort);
        if (filterKey == filter) return;
        var terms = ItemSearchQuery.Parse(p.Query);
        var query = rows.Where(r => r.Key.ItemId != 1 && (terms.Count == 0 || Matches(r.Key)));
        bool Matches(LedgerKey key)
        {
            var name = Name(key);
            foreach (var term in terms)
                if (name.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        filtered = Sorted(query);
        watchedValue = LedgerValuation.Evaluate(filtered, p.SelectedList is { } list ? p.ListPrices.GetValueOrDefault(list) ?? [] : []);
        treasureRows = Sorted(treasureRows);
        filterKey = filter;
    }
    private LedgerRow[] Sorted(IEnumerable<LedgerRow> query) =>
        (sort == 1 ? query.OrderByDescending(r => r.Closing) : sort == 2 ? query.OrderBy(r => Name(r.Key), StringComparer.OrdinalIgnoreCase)
            : query.OrderByDescending(r => Math.Abs(r.Net))).ThenBy(r => r.Key.ItemId).ThenBy(r => r.Key.HighQuality).ToArray();
    private void RebuildPeriod()
    {
        var p = plugin.Config.Ledger;
        var previousObservation = selectedBatch;
        var sources = AllowedSources().Where(id => !p.SelectedSource.HasValue || id == p.SelectedSource).ToArray();
        var books = sources.Where(plugin.Ledger.Books.ContainsKey).Select(id => plugin.Ledger.Books[id]).ToList();
        overlap = "";
        if (books.Count == 2 && books[0].Buckets.Select(b => b.CharacterId).Intersect(books[1].Buckets.Select(b => b.CharacterId)).Any())
        { books.RemoveAt(1); overlap = "These clients contain overlapping characters. Combined view uses this client's history only to prevent double-counting; select a single account to inspect the other."; }
        batches = books.SelectMany(b => b.Batches).OrderBy(b => b.At).ToArray();
        var period = LedgerPeriod.Create(date, p.Monthly, TimeZoneInfo.Local);
        rows = LedgerProjection.Build(batches, period);
        periodBatches = batches.Where(b => b.At >= period.Start && b.At < period.End).OrderByDescending(b => b.At).ToArray();
        selectedBatch = previousObservation == null ? null : periodBatches.FirstOrDefault(b => b.Source == previousObservation.Source && b.Sequence == previousObservation.Sequence);
        history = new(periodBatches);
        gil = rows.FirstOrDefault(r => r.Key.ItemId == 1);
        treasureRows = rows.Where(r => plugin.Ledger.Item(r.Key.ItemId).TreasureGroup.Length > 0).ToArray();
        heldValue = treasureRows.Sum(r => checked(r.Closing * plugin.Ledger.Item(r.Key.ItemId).VendorPrice));
        netValue = treasureRows.Sum(r => checked(r.Net * plugin.Ledger.Item(r.Key.ItemId).VendorPrice));
        baselineValue = treasureRows.Sum(r => checked(r.AddedBaseline * plugin.Ledger.Item(r.Key.ItemId).VendorPrice));
    }
    private string Name(LedgerKey key) => plugin.Ledger.Item(key.ItemId).Name + (key.HighQuality ? " · HQ" : "");
    private static string Signed(long n) => n > 0 ? $"+{n:N0}" : n < 0 ? $"-{-n:N0}" : "0";
    private static Vector4 Tone(long n) => n > 0 ? TraderStyle.Success : n < 0 ? TraderStyle.Danger : TraderStyle.Muted;
    private static string Signed(BigInteger n) => n.Sign > 0 ? $"+{n:N0}" : $"{n:N0}";
    private void DrawOverview()
    {
        var available = ImGui.GetContentRegionAvail().X;
        var columns = available >= TraderStyle.Px(1040) ? 4 : available >= TraderStyle.Px(500) ? 2 : 1;
        void Balance() => TraderStyle.SummaryBubble("GilBalance", UiIcon.Store, "Gil on hand", gil == null ? "Not observed" : $"{gil.Closing:N0}", "Recorded gil balance", TraderStyle.Accent, hero: true);
        if (ImGui.BeginTable("LedgerBalanceSummary", columns, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextColumn(); Balance();
            ImGui.TableNextColumn();
            TraderStyle.SummaryBubble("GilNet", UiIcon.Transfer, "Net gil change", gil == null ? "—" : Signed(gil.Net), "Observed this period", gil == null ? TraderStyle.Muted : Tone(gil.Net));
            ImGui.TableNextColumn();
            TraderStyle.SummaryBubble("TreasureBalance", UiIcon.Items, "Treasures held", $"{heldValue:N0}", "NPC value · separate from gil", TraderStyle.Gold);
            ImGui.TableNextColumn(); DrawWatchedValue();
            ImGui.EndTable();
        }
        if (gil != null)
        {
            ImGui.Dummy(new(0, TraderStyle.Px(4)));
            var movementColumns = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(600) ? 3 : 1;
            if (ImGui.BeginTable("GilBreakdown", movementColumns, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextColumn(); Movement("Opening gil", $"{gil.Opening:N0}", TraderStyle.Text);
                ImGui.TableNextColumn(); Movement("Gained", Signed(gil.Gained), Tone(gil.Gained));
                ImGui.TableNextColumn(); Movement("Lost / spent", Signed(-gil.Lost), Tone(-gil.Lost));
                ImGui.EndTable();
            }
            if (gil.AddedBaseline != 0) UiTone.Wrapped(TraderStyle.Muted, $"Coverage adjustment {Signed(gil.AddedBaseline)} gil · excluded from changes");
        }
        ImGui.Dummy(new(0, TraderStyle.Px(8)));
    }
    private void DrawWatchedValue()
    {
        var p = plugin.Config.Ledger;
        var list = p.Lists.FirstOrDefault(l => l.Id == p.SelectedList);
        var amount = watchedValue.NetValue;
        var fullValue = Signed(amount);
        // Very large user-entered prices stay exact in the calculation and tooltip.
        var displayValue = fullValue.Length <= 17 ? fullValue
            : (amount.Sign < 0 ? "−" : "+") + BigInteger.Abs(amount).ToString()[..4].Insert(1, ".") + "e" + (BigInteger.Abs(amount).ToString().Length - 1);
        var caption = list == null ? "Select a saved item list" : FitCaption(list.Name)
            + "\n" + (watchedValue.ObservedItems == 0 ? "No observed items"
                : watchedValue.PricedItems == 0 ? $"{watchedValue.UnpricedItems:N0} items need prices"
                : watchedValue.UnpricedItems > 0 ? $"{watchedValue.UnpricedItems:N0} unpriced · estimated gil"
                : $"All {watchedValue.PricedItems:N0} priced · estimated gil");
        TraderStyle.SummaryBubble("WatchedValue", UiIcon.Items, "Watched items", list == null || watchedValue.ObservedItems == 0 ? "—"
            : watchedValue.PricedItems == 0 ? "Not priced" : displayValue, caption,
            list == null || watchedValue.PricedItems == 0 ? TraderStyle.Muted : amount.Sign > 0 ? TraderStyle.Success : amount.Sign < 0 ? TraderStyle.Danger : TraderStyle.Muted);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(list == null ? "Choose a saved list in Items, then Edit to set gil per unit."
            : $"{list.Name}\nEstimated net item value: {fullValue} gil\n{watchedValue.PricedItems:N0}/{watchedValue.ObservedItems:N0} observed item types priced; {watchedValue.UnpricedItems:N0} unpriced.\nUses this period and account scope. Baselines are excluded. NQ and HQ use the same unit value.\nSeparate from actual gil and treasure value; never added to either. This is not realized profit.");
    }
    private static string FitCaption(string text)
    {
        var width = Math.Max(1, ImGui.GetContentRegionAvail().X - TraderStyle.Px(36));
        if (ImGui.CalcTextSize(text).X <= width) return text;
        var length = text.Length;
        while (length > 0 && ImGui.CalcTextSize(text[..length] + "…").X > width) length--;
        return text[..length] + "…";
    }
    private static void Movement(string label, string value, Vector4 tone)
    {
        ImGui.TextColored(TraderStyle.Muted, label);
        TraderStyle.NextAction(ImGui.CalcTextSize(value).X / TraderStyle.Scale);
        RightAligned(value, tone);
        ImGui.Spacing(); ImGui.Separator();
    }
    private static void RightAligned(string text, Vector4 tone)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X));
        ImGui.TextColored(tone, text);
    }
    private void DrawHistory()
    {
        TraderStyle.Guide("Recent changes", "Select an observation to inspect its gil and item changes. " + Help);
        TraderStyle.Pagination("LedgerHistoryPages", periodBatches.Length, 25, ref historyPage);
        if (periodBatches.Length == 0) { TraderStyle.EmptyState("A quiet period", "No changes detected. Last known balances are carried forward."); return; }
        var height = (Math.Min(selectedBatch == null ? 5 : 3, periodBatches.Length - historyPage * 25) * (ImGui.GetTextLineHeight() * 2 + TraderStyle.Px(22))) + TraderStyle.Px(44);
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(580);
        if (ImGui.BeginTable("LedgerHistory", wide ? 3 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, height)))
        {
            ImGui.TableSetupColumn("Observation", ImGuiTableColumnFlags.WidthStretch);
            if (wide) ImGui.TableSetupColumn("Detected", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(140));
            ImGui.TableSetupColumn("Gil change", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(145));
            ImGui.TableSetupScrollFreeze(0, 1); ImGui.TableHeadersRow();
            for (var index = historyPage * 25; index < Math.Min((historyPage + 1) * 25, periodBatches.Length); index++)
            {
                var b = periodBatches[index];
                ImGui.PushID($"{b.Source}/{b.Sequence}"); ImGui.TableNextRow(); ImGui.TableNextColumn();
                if (ImGui.Selectable(b.Name + "##Observation", selectedBatch == b, ImGuiSelectableFlags.SpanAllColumns)) selectedBatch = selectedBatch == b ? null : b;
                TraderStyle.Tooltip(b.Name + " · " + b.At.ToLocalTime().ToString("g"));
                var (changes, n) = history.SummaryAt(index);
                ImGui.TextColored(TraderStyle.Muted, changes == 0 ? "Opening / coverage adjustment" : $"{changes:N0} observed change{(changes == 1 ? "" : "s")}");
                if (wide) ImGui.TableNextColumn();
                ImGui.TextColored(TraderStyle.Muted, b.At.ToLocalTime().ToString("MMM d · HH:mm:ss"));
                ImGui.TableNextColumn();
                RightAligned(Signed(n), Tone(n)); ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (selectedBatch is { } selectedObservation)
        {
            ImGui.Spacing();
            TraderStyle.Guide("Observation details", "Unclassified cache differences. Changes could have happened at any point since the preceding observation, including while this client was offline. Opening and coverage adjustments are excluded from period gains and losses.");
            TraderStyle.NextAction("Close details");
            if (TraderStyle.SmallAction("Close details")) selectedBatch = null;
            UiTone.Wrapped(TraderStyle.Muted, $"{selectedObservation.Name} · {selectedObservation.At.ToLocalTime():g}");
            if (ImGui.BeginTable("LedgerObservationDetails", 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY,
                    new(0, Math.Min(TraderStyle.Px(280), (selectedObservation.Changes.Length * 2 + 1) * (ImGui.GetTextLineHeight() + TraderStyle.Px(8))))))
            {
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Change", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(145));
                ImGui.TableSetupScrollFreeze(0, 1); ImGui.TableHeadersRow();
                foreach (var c in selectedObservation.Changes.Take(100))
                {
                    ImGui.TableNextRow(); ImGui.TableNextColumn();
                    UiTone.Wrapped(TraderStyle.Text, Name(c.Key));
                    ImGui.TextColored(TraderStyle.Muted, c.Baseline ? "Opening / coverage" : "Unclassified");
                    ImGui.TableNextColumn(); RightAligned(Signed(c.Delta), c.Baseline ? TraderStyle.Muted : Tone(c.Delta));
                }
                ImGui.EndTable();
            }
            if (selectedObservation.Changes.Length > 100) ImGui.TextDisabled("Showing the first 100 changes. Use Items for the complete period totals.");
        }
    }
    private void DrawItems(bool treasures)
    {
        if (!treasures) DrawLists();
        else
        {
            TraderStyle.Guide("Salvaged treasures", "Salvaged and Extravagant Salvaged items at the game's NPC sale price. This value is separate from gil on hand. Removed treasures are not automatically labeled sales. Sale proceeds, when reflected by the cache, are already part of gil change. Coverage adjustments are opening stock, not earnings.");
            if (ImGui.CollapsingHeader("Valuation details"))
            {
                ImGui.TextColored(Tone(netValue), $"Net value change   {Signed(netValue)} gil");
                ImGui.TextColored(TraderStyle.Muted, $"Coverage adjustment   {Signed(baselineValue)} gil");
                if (gil != null)
                    ImGui.TextColored(TraderStyle.Text, $"Gil + held treasure value   {checked(gil.Closing + heldValue):N0} gil");
            }
        }
        Rebuild();
        var display = treasures ? treasureRows : filtered;
        ImGui.AlignTextToFramePadding(); ImGui.TextColored(TraderStyle.Muted, $"{display.Length:N0} item{(display.Length == 1 ? "" : "s")}");
        TraderStyle.NextAction(195); ImGui.SetNextItemWidth(TraderStyle.Px(195));
        if (ImGui.Combo("##LedgerSort", ref sort, Sorts, Sorts.Length)) { page = 0; Rebuild(); display = treasures ? treasureRows : filtered; }
        TraderStyle.Tooltip("Sort items");
        TraderStyle.Pagination("LedgerItemPages", display.Length, 50, ref page);
        if (display.Length == 0) { TraderStyle.EmptyState("No matching items", "Choose another list or period. Newly tracked stock appears as a baseline, not as a gain."); return; }
        var tableHeight = (Math.Min(8, Math.Min(50, display.Length - page * 50)) + 1) * (ImGui.GetTextLineHeight() + ImGui.GetStyle().CellPadding.Y * 2)
            + ImGui.GetStyle().ScrollbarSize + TraderStyle.Px(8);
        var showValue = treasures && ImGui.GetContentRegionAvail().X >= TraderStyle.Px(620);
        if (ImGui.BeginTable("LedgerItems", showValue ? 4 : 3, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, tableHeight)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("On hand", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(110));
            ImGui.TableSetupColumn("Net change", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(135));
            if (showValue) ImGui.TableSetupColumn("NPC value", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(140));
            ImGui.TableHeadersRow();
            foreach (var r in display.Skip(page * 50).Take(50))
            {
                ImGui.PushID($"{r.Key.ItemId}:{r.Key.HighQuality}"); ImGui.TableNextRow(); ImGui.TableNextColumn(); ItemIcons.Draw(r.Key.ItemId);
                if (ImGui.Selectable(Name(r.Key), selected == r.Key, ImGuiSelectableFlags.SpanAllColumns)) selected = selected == r.Key ? null : r.Key;
                TraderStyle.Tooltip(Name(r.Key));
                ImGui.TableNextColumn(); RightAligned($"{r.Closing:N0}", TraderStyle.Text);
                ImGui.TableNextColumn(); RightAligned(Signed(r.Net), Tone(r.Net));
                if (showValue) { ImGui.TableNextColumn(); RightAligned($"{checked(r.Closing * plugin.Ledger.Item(r.Key.ItemId).VendorPrice):N0}", TraderStyle.Gold); }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (!ReferenceEquals(detailSource, display) || detailSelection != selected)
        {
            detailSource = display;
            detailSelection = selected;
            detailRow = selected == null ? null : display.FirstOrDefault(r => r.Key == selected);
        }
        if (selected is { } key && detailRow is { } detail)
        {
            ImGui.Spacing(); TraderStyle.Section(Name(key));
            TraderStyle.NextAction("Close details");
            if (TraderStyle.SmallAction("Close details")) selected = null;
            TraderStyle.NextAction(32);
            TraderStyle.Help("LedgerItemHelp", "Item movement", "Opening stock and coverage adjustments are excluded from gains and losses. Net change is gained less lost. Item quantities are separate from gil. These are observed differences, and do not identify sales or profit.");
            var detailColumns = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(650) ? 4 : 2;
            if (ImGui.BeginTable("LedgerItemBalance", detailColumns, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextColumn(); Movement("Opening", $"{detail.Opening:N0}", TraderStyle.Text);
                ImGui.TableNextColumn(); Movement("Gained", Signed(detail.Gained), Tone(detail.Gained));
                ImGui.TableNextColumn(); Movement("Lost", Signed(-detail.Lost), Tone(-detail.Lost));
                ImGui.TableNextColumn(); Movement("Coverage", Signed(detail.AddedBaseline), TraderStyle.Muted);
                ImGui.EndTable();
            }
            if (treasures) ImGui.TextColored(TraderStyle.Gold, $"Held NPC value   {checked(detail.Closing * plugin.Ledger.Item(key.ItemId).VendorPrice):N0} gil");
            else if (plugin.Config.Ledger.SelectedList is { } listId && plugin.Config.Ledger.ListPrices.GetValueOrDefault(listId)?.TryGetValue(key.ItemId, out var unitValue) == true)
            {
                var estimate = new BigInteger(detail.Net) * unitValue;
                UiTone.Wrapped(estimate.Sign > 0 ? TraderStyle.Success : estimate.Sign < 0 ? TraderStyle.Danger : TraderStyle.Muted,
                    $"{unitValue:N0} gil / unit · net value {Signed(estimate)} gil");
            }
            if (detail.MatchedInternal > 0) ImGui.TextWrapped($"{detail.MatchedInternal:N0} units matched to confirmed transfers within these accounts; excluded from gained/lost.");
            if (ImGui.BeginTable("LedgerItemObservations", 2, TraderStyle.DataTable))
            {
                ImGui.TableSetupColumn("Observation", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Changes", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableHeadersRow();
                foreach (var (b, changes) in history.ForItem(key))
                {
                    ImGui.TableNextRow(); ImGui.TableNextColumn(); UiTone.Wrapped(TraderStyle.Text, b.Name);
                    ImGui.TextColored(TraderStyle.Muted, $"{b.At.ToLocalTime():MMM d · HH:mm}");
                    ImGui.TableNextColumn();
                    foreach (var c in changes)
                        UiTone.Wrapped(c.Baseline ? TraderStyle.Muted : Tone(c.Delta), Signed(c.Delta) + (c.Baseline ? " · coverage" : " · unclassified"));
                }
                ImGui.EndTable();
            }
        }
    }
    private void DrawLists()
    {
        var p = plugin.Config.Ledger;
        var saved = p.Lists.FirstOrDefault(l => l.Id == p.SelectedList);
        var label = saved == null ? p.Query.Length == 0 ? "All items" : "Custom filter"
            : saved.Name + (saved.Query == p.Query ? "" : " · modified");
        var editWidth = Math.Max(TraderStyle.Px(84), ImGui.CalcTextSize("Edit").X + TraderStyle.Px(48));
        var gap = ImGui.GetStyle().ItemSpacing.X;
        ImGui.SetNextItemWidth(Math.Max(TraderStyle.Px(100), ImGui.GetContentRegionAvail().X - editWidth - gap));
        if (ImGui.BeginCombo("##LedgerList", label))
        {
            if (ImGui.Selectable("All items", saved == null && p.Query.Length == 0)) { p.SelectedList = null; p.Query = ""; page = 0; plugin.Save(); }
            foreach (var list in p.Lists) if (ImGui.Selectable($"{list.Name}##{list.Id}", saved == list)) { p.SelectedList = list.Id; p.Query = list.Query; page = 0; plugin.Save(); }
            ImGui.EndCombo();
        }
        TraderStyle.Tooltip(label + (p.Query.Length == 0 ? " · showing every item" : " · " + p.Query));
        ImGui.SameLine();
        if (TraderStyle.SecondaryButton("Edit##LedgerLists", new(editWidth / TraderStyle.Scale, 0))) OpenListEditor();
        TraderStyle.Tooltip("Create, rename, update or delete item lists. Recorded history is unchanged.");
        DrawListEditor();
    }
    private void OpenListEditor()
    {
        var p = plugin.Config.Ledger;
        listDrafts = p.Lists.Select(l => new SavedItemSearch { Id = l.Id, Name = l.Name, Query = l.Query }).ToList();
        priceDrafts = LedgerValuation.CopyPrices(p.ListPrices);
        priceInputs.Clear(); invalidPrices.Clear(); priceQuery = null; priceList = null; pricePage = 0;
        editingList = p.SelectedList;
        customDraftQuery = p.Query;
        if (listDrafts.FirstOrDefault(l => l.Id == editingList) is { } saved) saved.Query = p.Query;
        else editingList = null;
        listDraftsValid = ValidListDrafts();
        showListEditor = true;
    }
    private void NewListDraft()
    {
        if (listDrafts == null) return;
        var query = listDrafts.FirstOrDefault(l => l.Id == editingList)?.Query ?? customDraftQuery;
        var name = "New list";
        for (var suffix = 2; listDrafts.Any(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); suffix++) name = "New list " + suffix;
        var draft = new SavedItemSearch { Name = name, Query = query };
        listDrafts.Add(draft); editingList = draft.Id; listDraftsValid = ValidListDrafts();
    }
    private bool ValidListDrafts()
    {
        if (listDrafts == null) return false;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        listDraftError = "";
        if (!listDrafts.All(l => l.Name.Trim().Length > 0 && names.Add(l.Name.Trim()))) listDraftError = "Each list needs a unique, non-empty name.";
        try { foreach (var query in listDrafts.Select(l => l.Query).Append(customDraftQuery)) ItemSearchQuery.Parse(query); }
        catch (ArgumentException ex) { listDraftError = ex.Message; }
        if (invalidPrices.Count > 0) listDraftError = $"{invalidPrices.Count:N0} invalid item value(s). Use nonnegative whole gil or leave blank.";
        return listDraftError.Length == 0;
    }
    private void SaveListDrafts()
    {
        if (!ValidListDrafts()) return;
        var p = plugin.Config.Ledger;
        foreach (var draft in listDrafts!) draft.Name = draft.Name.Trim();
        p.Lists = listDrafts!;
        p.ListPrices = priceDrafts.Where(pair => listDrafts!.Any(l => l.Id == pair.Key)).ToDictionary(pair => pair.Key, pair => new Dictionary<uint, long>(pair.Value));
        p.SelectedList = editingList;
        p.Query = listDrafts!.FirstOrDefault(l => l.Id == editingList)?.Query ?? customDraftQuery;
        page = 0; filterKey = null; plugin.Save(); listDrafts = null;
    }
    private void DrawListEditor()
    {
        if (showListEditor) { ImGui.OpenPopup("Item lists###LedgerListEditor"); showListEditor = false; }
        TraderStyle.DialogSize(760, 640);
        if (!ImGui.BeginPopupModal("Item lists###LedgerListEditor", ImGuiWindowFlags.NoResize)) return;
        if (listDrafts == null) { ImGui.CloseCurrentPopup(); ImGui.EndPopup(); return; }
        var footerWidth = ImGui.CalcTextSize("Save & use").X + ImGui.CalcTextSize("Cancel").X + TraderStyle.Px(110);
        var footerHeight = TraderStyle.Px(ImGui.GetContentRegionAvail().X >= footerWidth ? 62 : 108);
        if (!listDraftsValid) footerHeight += ImGui.GetTextLineHeight() * 2 + TraderStyle.Px(8);
        if (invalidPrices.Count > 0) footerHeight += ImGui.GetFrameHeight() + TraderStyle.Px(8);
        ImGui.BeginChild("LedgerListFields", new(0, -footerHeight));
        TraderStyle.Guide("Manage item lists", "Lists filter this view; all item history keeps recording. Unit values estimate gains and losses for each list, independently of store prices. Edit several lists before saving. Cancel discards all changes. Partial names work, separated by commas. Leave item names blank to show all items.");
        var draft = listDrafts.FirstOrDefault(l => l.Id == editingList);
        var newWidth = Math.Max(TraderStyle.Px(112), ImGui.CalcTextSize("New list").X + TraderStyle.Px(48));
        ImGui.SetNextItemWidth(Math.Max(TraderStyle.Px(100), ImGui.GetContentRegionAvail().X - newWidth - ImGui.GetStyle().ItemSpacing.X));
        if (ImGui.BeginCombo("##LedgerEditorSelection", draft?.Name is { Length: > 0 } previewName ? previewName : draft == null ? "Custom filter / all items" : "Unnamed list"))
        {
            if (ImGui.Selectable("Custom filter / all items", editingList == null)) editingList = null;
            foreach (var candidate in listDrafts)
                if (ImGui.Selectable((candidate.Name.Length == 0 ? "Unnamed list" : candidate.Name) + "##" + candidate.Id, candidate.Id == editingList)) editingList = candidate.Id;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (TraderStyle.SecondaryButton("New list", new(newWidth / TraderStyle.Scale, 0))) NewListDraft();
        TraderStyle.Tooltip("Create a new list using the current item names.");
        draft = listDrafts.FirstOrDefault(l => l.Id == editingList);
        if (draft != null)
        {
            var name = draft.Name;
            TraderStyle.FieldLabel("List name");
            if (ImGui.InputText("##LedgerDraftName", ref name, 80)) { draft.Name = name; listDraftsValid = ValidListDrafts(); }
            if (name.Trim().Length == 0) UiTone.Wrapped(TraderStyle.Gold, "Give this list a name.");
            else if (listDrafts.Any(l => l != draft && l.Name.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)))
                UiTone.Wrapped(TraderStyle.Gold, "Another list already uses this name.");
        }
        var query = draft?.Query ?? customDraftQuery;
        TraderStyle.FieldLabel("Item names · comma-separated, partial matches");
        if (ImGui.InputTextWithHint("##LedgerDraftQuery", "ceruleum, coke, hardened sap", ref query, ItemSearchQuery.MaximumQueryLength))
        { if (draft != null) draft.Query = query; else customDraftQuery = query; listDraftsValid = ValidListDrafts(); }
        if (TraderStyle.SmallAction("Show all items")) { if (draft != null) draft.Query = ""; else customDraftQuery = ""; listDraftsValid = ValidListDrafts(); }
        if (draft != null) DrawPriceEditor(draft);
        else UiTone.Wrapped(TraderStyle.Muted, "Create a saved list to set item values.");
        if (draft != null)
        {
            ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
            if (TraderStyle.ConfirmButton("LedgerDeleteDraft", "Delete list…", "Delete this item list?",
                    $"Remove “{draft.Name}”? Recorded history is kept. The deletion is applied only when you save this window.", "Delete list"))
            { listDrafts.Remove(draft); priceDrafts.Remove(draft.Id); invalidPrices.RemoveWhere(k => k.List == draft.Id); editingList = null; customDraftQuery = draft.Query; listDraftsValid = ValidListDrafts(); }
        }
        ImGui.EndChild();
        ImGui.Separator();
        if (!listDraftsValid) UiTone.Wrapped(TraderStyle.Gold, listDraftError);
        if (invalidPrices.Count > 0 && TraderStyle.SmallAction("Discard invalid values"))
        { foreach (var key in invalidPrices) priceInputs.Remove(key); invalidPrices.Clear(); listDraftsValid = ValidListDrafts(); }
        ImGui.BeginDisabled(!listDraftsValid);
        if (TraderStyle.PrimaryButton("Save & use")) { SaveListDrafts(); ImGui.CloseCurrentPopup(); }
        ImGui.EndDisabled(); TraderStyle.NextAction("Cancel");
        if (TraderStyle.SecondaryButton("Cancel")) { listDrafts = null; ImGui.CloseCurrentPopup(); }
        TraderStyle.Tooltip("Discard all edits made in this window.");
        ImGui.EndPopup();
    }
    private void DrawPriceEditor(SavedItemSearch draft)
    {
        if (priceQuery != draft.Query || priceList != draft.Id)
        {
            priceQueryError = "";
            try { priceItems = plugin.Ledger.PriceItems(draft.Query); }
            catch (ArgumentException ex) { priceItems = []; priceQueryError = ex.Message; }
            priceQuery = draft.Query; priceList = draft.Id; pricePage = 0;
        }
        if (!priceDrafts.TryGetValue(draft.Id, out var prices)) priceDrafts[draft.Id] = prices = [];
        ImGui.Spacing(); ImGui.Separator();
        TraderStyle.Guide("Item values", "Set an optional gil-per-unit value for each exact item. The same value applies to NQ and HQ. Blank means unpriced; zero is a deliberate zero value. Prices belong only to this saved list and do not change store prices. The summary values net observed gains and losses, excluding baseline stock. These estimates are separate from gil and treasures, not realized profit.");
        if (priceQueryError.Length > 0) { UiTone.Wrapped(TraderStyle.Gold, priceQueryError); return; }
        ImGui.TextColored(TraderStyle.Muted, $"{priceItems.Length:N0} matching items · blank = unpriced");
        if (priceItems.Length == 0) { UiTone.Wrapped(TraderStyle.Muted, "No game items match these names."); return; }
        TraderStyle.Pagination("LedgerPricePages", priceItems.Length, 20, ref pricePage);
        var height = Math.Min(TraderStyle.Px(220), (Math.Min(4, priceItems.Length - pricePage * 20) + 1) * (ImGui.GetFrameHeight() + TraderStyle.Px(16)));
        if (ImGui.BeginTable("LedgerPriceItems", 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, height)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Gil / unit", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(180));
            ImGui.TableHeadersRow();
            foreach (var item in priceItems.Skip(pricePage * 20).Take(20))
            {
                var key = (draft.Id, item.ItemId);
                if (!priceInputs.TryGetValue(key, out var input)) priceInputs[key] = input = prices.TryGetValue(item.ItemId, out var price) ? price.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
                ImGui.PushID(item.ItemId.ToString()); ImGui.TableNextRow(); ImGui.TableNextColumn();
                ItemIcons.Draw(item.ItemId); ImGui.TextWrapped(item.Name); TraderStyle.Tooltip($"{item.Name} · item #{item.ItemId}\nNQ and HQ share this unit value.");
                ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1);
                if (ImGui.InputTextWithHint("##UnitValue", "Not priced", ref input, 24))
                {
                    priceInputs[key] = input;
                    if (LedgerValuation.TryReadUnitPrice(input, out var value))
                    {
                        invalidPrices.Remove(key);
                        if (value.HasValue) prices[item.ItemId] = value.Value; else prices.Remove(item.ItemId);
                    }
                    else invalidPrices.Add(key);
                    listDraftsValid = ValidListDrafts();
                }
                if (invalidPrices.Contains(key)) ImGui.TextColored(TraderStyle.Danger, "Whole gil only");
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
    }
}
