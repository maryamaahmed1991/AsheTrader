using System.Numerics;
using AsheTrader.Core.Ledger;
using AsheTrader.Core.Search;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed class LedgerPanel(Plugin plugin)
{
    internal const string Help = "The Ledger reads Allagan Tools caches once a minute, without logging characters in. Opening stock and newly discovered storage are baselines, not earnings. Changes are dated when detected, not when they happened in game. Gil and item changes remain unclassified unless evidence exists. Confirmed Ashe's Trader movements between both tracked accounts are excluded from combined gains/losses when both observations are available. Other internal movements still cancel in net totals after both caches update. Offline or missing storage keeps its last balance. Treasure value uses NPC sale prices; it is not additional gil income. Saved lists only filter the view and never reset recording.";
    private DateOnly date = DateOnly.FromDateTime(DateTime.Now);
    private string dateText = DateTime.Now.ToString("yyyy-MM-dd"), dateError = "", listName = "";
    private int revision = -1, page, historyPage, sort;
    private string filterKey = "";
    private LedgerRow[] rows = [], filtered = [], treasureRows = [];
    private LedgerBatch[] batches = [], periodBatches = [];
    private LedgerKey? selected;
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
                var tab = p.Tab;
                if (TraderStyle.Segmented("LedgerSections", Tabs, ref tab)) { p.Tab = tab; page = 0; plugin.Save(); }
                if (batches.Length == 0) TraderStyle.EmptyState("Your ledger starts here", "Complete cached character and retainer balances become opening stock. Leave Allagan Tools and AutoRetainer enabled; no character visits are needed.");
                else if (tab == 0) DrawOverview();
                else DrawItems(tab == 2);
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
                ImGui.TextWrapped("History stays on your own paired clients. Update both to this version for synchronization. Friends and stores cannot read this ledger.");
                foreach (var book in service.Books.Values)
                    ImGui.TextWrapped($"{book.Batches.LastOrDefault()?.Name ?? "This client"}: {book.Sequence:N0} observations; latest change {book.LastAt?.ToLocalTime():g}");
                ImGui.TextWrapped("Cache retrieval time is not the last time each inventory was seen in-game. Stale caches can temporarily skew combined balances. Paused recording keeps history; changes while paused are detected when recording resumes.");
                foreach (var warning in service.Warnings.Take(100)) UiTone.Wrapped(TraderStyle.Gold, warning);
            }
        }
        ImGui.EndChild();
    }
    private void DrawControls()
    {
        TraderStyle.DisplayText("Your books, at a glance", 1.4f, TraderStyle.Text);
        ImGui.TextColored(TraderStyle.Muted, "Gil, inventory and treasure across your accounts");
        ImGui.Spacing();
        var p = plugin.Config.Ledger; var period = p.Monthly ? 1 : 0;
        if (TraderStyle.Segmented("LedgerPeriod", Periods, ref period)) { p.Monthly = period == 1; page = historyPage = 0; plugin.Save(); }
        if (TraderStyle.SmallAction("<##LedgerPrevious")) MoveDate(-1);
        ImGui.SameLine(); ImGui.SetNextItemWidth(TraderStyle.Px(120));
        if (ImGui.InputText("##LedgerDate", ref dateText, 10, ImGuiInputTextFlags.EnterReturnsTrue))
        {
            if (DateOnly.TryParseExact(dateText, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var next) && next.Year >= 2020 && next <= DateOnly.FromDateTime(DateTime.Now))
            { date = next; dateError = ""; page = historyPage = 0; }
            else dateError = "Enter a date as YYYY-MM-DD, between 2020 and today.";
        }
        TraderStyle.Tooltip("Enter a date and press Enter. Monthly view uses that date's month.");
        ImGui.SameLine(); ImGui.BeginDisabled(p.Monthly ? date.Year == DateTime.Now.Year && date.Month == DateTime.Now.Month : date == DateOnly.FromDateTime(DateTime.Now));
        if (TraderStyle.SmallAction(">##LedgerNext")) MoveDate(1); ImGui.EndDisabled();
        ImGui.SameLine(); if (TraderStyle.SmallAction("Today")) { date = DateOnly.FromDateTime(DateTime.Now); dateText = date.ToString("yyyy-MM-dd"); dateError = ""; }
        TraderStyle.NextAction(220); ImGui.SetNextItemWidth(TraderStyle.Px(220));
        var current = p.SelectedSource.HasValue ? SourceName(p.SelectedSource.Value) : "All tracked accounts";
        if (ImGui.BeginCombo("##LedgerAccounts", current))
        {
            if (ImGui.Selectable("All tracked accounts", !p.SelectedSource.HasValue)) { p.SelectedSource = null; plugin.Save(); }
            foreach (var source in AllowedSources()) if (ImGui.Selectable(SourceName(source), p.SelectedSource == source)) { p.SelectedSource = source; plugin.Save(); }
            ImGui.EndCombo();
        }
        if (dateError.Length > 0) UiTone.Wrapped(TraderStyle.Gold, dateError);
        UiTone.Wrapped(TraderStyle.Muted, $"{(p.Monthly ? date.ToString("MMMM yyyy") : date.ToString("MMMM d, yyyy"))} · {TimeZoneInfo.Local.StandardName} · observed cache changes");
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
        var key = $"{date}|{p.Monthly}|{p.SelectedSource}|{p.Query}|{sort}|{plugin.Config.Workflow.ExpectedRemotePeerId}";
        if (revision == plugin.Ledger.Revision && key == filterKey) return;
        revision = plugin.Ledger.Revision; filterKey = key; selectedBatch = null;
        var sources = AllowedSources().Where(id => !p.SelectedSource.HasValue || id == p.SelectedSource).ToArray();
        var books = sources.Where(plugin.Ledger.Books.ContainsKey).Select(id => plugin.Ledger.Books[id]).ToList();
        overlap = "";
        if (books.Count == 2 && books[0].Buckets.Select(b => b.CharacterId).Intersect(books[1].Buckets.Select(b => b.CharacterId)).Any())
        { books.RemoveAt(1); overlap = "These clients contain overlapping characters. Combined view uses this client's history only to prevent double-counting; select a single account to inspect the other."; }
        batches = books.SelectMany(b => b.Batches).OrderBy(b => b.At).ToArray();
        var period = LedgerPeriod.Create(date, p.Monthly, TimeZoneInfo.Local);
        rows = LedgerProjection.Build(batches, period);
        periodBatches = batches.Where(b => b.At >= period.Start && b.At < period.End).OrderByDescending(b => b.At).ToArray();
        var terms = ItemSearchQuery.Parse(p.Query);
        var query = rows.Where(r => r.Key.ItemId != 1 && (terms.Count == 0 || terms.Any(t => Name(r.Key).Contains(t, StringComparison.OrdinalIgnoreCase))));
        filtered = (sort == 1 ? query.OrderByDescending(r => r.Closing) : sort == 2 ? query.OrderBy(r => Name(r.Key), StringComparer.OrdinalIgnoreCase)
            : query.OrderByDescending(r => Math.Abs(r.Net))).ToArray();
        var treasureQuery = rows.Where(r => plugin.Ledger.Item(r.Key.ItemId).TreasureGroup.Length > 0);
        treasureRows = (sort == 1 ? treasureQuery.OrderByDescending(r => r.Closing) : sort == 2 ? treasureQuery.OrderBy(r => Name(r.Key), StringComparer.OrdinalIgnoreCase)
            : treasureQuery.OrderByDescending(r => Math.Abs(r.Net))).ToArray();
    }
    private string Name(LedgerKey key) => plugin.Ledger.Item(key.ItemId).Name + (key.HighQuality ? " · HQ" : "");
    private static string Signed(long n) => n > 0 ? $"+{n:N0}" : n < 0 ? $"-{-n:N0}" : "0";
    private static Vector4 Tone(long n) => n > 0 ? TraderStyle.Success : n < 0 ? TraderStyle.Danger : TraderStyle.Muted;
    private long Value(Func<LedgerRow, long> quantity) => rows.Sum(r => plugin.Ledger.Item(r.Key.ItemId).TreasureGroup.Length > 0
        ? checked(quantity(r) * plugin.Ledger.Item(r.Key.ItemId).VendorPrice) : 0);
    private void DrawOverview()
    {
        var gil = rows.FirstOrDefault(r => r.Key.ItemId == 1);
        Metrics(("Gil on hand", gil == null ? "Not observed" : $"{gil.Closing:N0}", UiIcon.Store, TraderStyle.Accent, "Current recorded balance"),
            ("Net gil change", gil == null ? "—" : Signed(gil.Net), UiIcon.Transfer, gil == null ? TraderStyle.Muted : Tone(gil.Net), "Gains less losses this period"),
            ("Treasures held", $"{Value(r => r.Closing):N0}", UiIcon.Items, TraderStyle.Gold, "Gil value at NPC sale prices"));
        if (gil != null)
        {
            ImGui.Spacing();
            var columns = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(720) ? 4 : 2;
            if (ImGui.BeginTable("GilBreakdown", columns, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextColumn(); TraderStyle.SummaryBubble("Opening", UiIcon.None, "Opening gil", $"{gil.Opening:N0}", "", TraderStyle.Text, true);
                ImGui.TableNextColumn(); TraderStyle.SummaryBubble("Gained", UiIcon.None, "Gained", gil.Gained == 0 ? "0" : $"+{gil.Gained:N0}", "", Tone(gil.Gained), true);
                ImGui.TableNextColumn(); TraderStyle.SummaryBubble("Lost", UiIcon.None, "Lost / spent", gil.Lost == 0 ? "0" : $"-{gil.Lost:N0}", "", Tone(-gil.Lost), true);
                ImGui.TableNextColumn(); TraderStyle.SummaryBubble("Closing", UiIcon.None, "Current gil", $"{gil.Closing:N0}", "", TraderStyle.Text, true);
                ImGui.EndTable();
            }
            if (gil.AddedBaseline != 0) UiTone.Wrapped(TraderStyle.Muted, $"Opening / coverage adjustments: {Signed(gil.AddedBaseline)} gil · excluded from gains and losses");
        }
        ImGui.TextDisabled("Net balance change is not a profit calculation.");
        ImGui.SameLine(); TraderStyle.Help("LedgerEvidence", "What changed, and why", Help);
        ImGui.Dummy(new(0, TraderStyle.Px(12)));
        TraderStyle.Section("Observed changes", "Select an observation to inspect its item and gil changes.");
        DrawHistory();
    }
    private static void Metrics(params (string Label, string Value, UiIcon Icon, Vector4 Tone, string Caption)[] metrics)
    {
        var available = ImGui.GetContentRegionAvail().X;
        var cols = available >= TraderStyle.Px(780) ? metrics.Length : available >= TraderStyle.Px(520) ? 2 : 1;
        ImGui.Spacing();
        if (!ImGui.BeginTable("LedgerMetrics", cols, ImGuiTableFlags.SizingStretchSame)) return;
        foreach (var m in metrics)
        {
            ImGui.TableNextColumn(); TraderStyle.SummaryBubble(m.Label, m.Icon, m.Label, m.Value, m.Caption, m.Tone);
        }
        ImGui.EndTable();
    }
    private void DrawHistory()
    {
        TraderStyle.Pagination("LedgerHistoryPages", periodBatches.Length, 25, ref historyPage);
        if (periodBatches.Length == 0) { ImGui.TextWrapped("No changes detected in this period. Last known balances are carried forward; this does not prove the game inventories were unchanged."); return; }
        if (ImGui.BeginTable("LedgerHistory", 3, TraderStyle.DataTable))
        {
            ImGui.TableSetupColumn("Detected", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(135));
            ImGui.TableSetupColumn("Account / observation"); ImGui.TableSetupColumn("Gil change", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(120)); ImGui.TableHeadersRow();
            foreach (var b in periodBatches.Skip(historyPage * 25).Take(25))
            {
                ImGui.PushID($"{b.Source}/{b.Sequence}"); ImGui.TableNextRow(); ImGui.TableNextColumn();
                ImGui.TextUnformatted(b.At.ToLocalTime().ToString("MMM d · HH:mm:ss")); ImGui.TableNextColumn();
                if (ImGui.Selectable($"{b.Name} · {b.Changes.Count(c => !c.Baseline)} changes", selectedBatch == b, ImGuiSelectableFlags.SpanAllColumns)) selectedBatch = b;
                ImGui.TableNextColumn(); var n = b.Changes.Where(c => c.ItemId == 1 && !c.Baseline).Sum(c => c.Delta); ImGui.TextColored(Tone(n), Signed(n)); ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (selectedBatch is { } selectedObservation)
        {
            TraderStyle.Section("Observation details", $"{selectedObservation.Name} · {selectedObservation.At.ToLocalTime():g}");
            ImGui.TextWrapped("Unclassified cache differences. Changes could have happened at any point since the preceding observation, including while this client was offline.");
            foreach (var c in selectedObservation.Changes.Take(100))
                ImGui.TextColored(c.Baseline ? TraderStyle.Muted : Tone(c.Delta), $"{Name(c.Key)}: {Signed(c.Delta)}{(c.Baseline ? " · opening / coverage adjustment" : "")}");
            if (selectedObservation.Changes.Length > 100) ImGui.TextDisabled("Showing the first 100 changes. Use Items for the complete period totals.");
        }
    }
    private void DrawItems(bool treasures)
    {
        if (!treasures) DrawLists();
        else
        {
            Metrics(("Treasures held", $"{Value(r => r.Closing):N0}", UiIcon.Items, TraderStyle.Gold, "Gil value at NPC sale prices"),
                ("Value change", Signed(Value(r => r.Net)), UiIcon.Transfer, Tone(Value(r => r.Net)), "Gains less losses this period"),
                ("Coverage adjustment", Signed(Value(r => r.AddedBaseline)), UiIcon.Info, TraderStyle.Muted, "Opening stock, not earnings"));
            ImGui.TextWrapped("Salvaged and Extravagant Salvaged items at the game's NPC sale price. Removed treasures are not automatically labeled sales. Sale proceeds, when reflected by the cache, are already part of gil change.");
            if (rows.FirstOrDefault(r => r.Key.ItemId == 1) is { } gil)
                ImGui.TextColored(TraderStyle.Accent, $"Gil + held treasures: {checked(gil.Closing + Value(r => r.Closing)):N0} gil");
        }
        Rebuild();
        ImGui.SetNextItemWidth(TraderStyle.Px(170));
        if (ImGui.Combo("Sort by##Ledger", ref sort, Sorts, Sorts.Length)) { revision = -1; page = 0; Rebuild(); }
        var display = treasures ? treasureRows : filtered;
        TraderStyle.Pagination("LedgerItemPages", display.Length, 50, ref page);
        if (display.Length == 0) { TraderStyle.EmptyState("No matching items", "Choose another list or period. Newly tracked stock appears as a baseline, not as a gain."); return; }
        var tableHeight = (Math.Min(12, Math.Min(50, display.Length - page * 50)) + 1) * (ImGui.GetTextLineHeight() + ImGui.GetStyle().CellPadding.Y * 2)
            + ImGui.GetStyle().ScrollbarSize + TraderStyle.Px(8);
        if (ImGui.BeginTable("LedgerItems", 7, TraderStyle.DataTable | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY, new(0, tableHeight)))
        {
            ImGui.TableSetupScrollFreeze(1, 1);
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(210));
            foreach (var title in new[] { "Current", treasures ? "Held value" : "Net", "Gained", "Lost", "Opening", "Baseline +/-" })
                ImGui.TableSetupColumn(title, ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(90));
            ImGui.TableHeadersRow();
            foreach (var r in display.Skip(page * 50).Take(50))
            {
                ImGui.PushID($"{r.Key.ItemId}:{r.Key.HighQuality}"); ImGui.TableNextRow(); ImGui.TableNextColumn(); ItemIcons.Draw(r.Key.ItemId);
                if (ImGui.Selectable(Name(r.Key), selected == r.Key, ImGuiSelectableFlags.SpanAllColumns)) selected = r.Key;
                TraderStyle.Tooltip(Name(r.Key));
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{r.Closing:N0}");
                ImGui.TableNextColumn(); ImGui.TextColored(treasures ? TraderStyle.Accent : Tone(r.Net), treasures ? $"{checked(r.Closing * plugin.Ledger.Item(r.Key.ItemId).VendorPrice):N0}" : Signed(r.Net));
                ImGui.TableNextColumn(); ImGui.TextColored(Tone(r.Gained), Signed(r.Gained));
                ImGui.TableNextColumn(); ImGui.TextColored(Tone(-r.Lost), Signed(-r.Lost));
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{r.Opening:N0}");
                ImGui.TableNextColumn(); ImGui.TextColored(TraderStyle.Muted, Signed(r.AddedBaseline));
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (selected is { } key && display.FirstOrDefault(r => r.Key == key) is { } detail)
        {
            TraderStyle.Section(Name(key), $"Opening {detail.Opening:N0} + baseline {Signed(detail.AddedBaseline)} + gained {detail.Gained:N0} − lost {detail.Lost:N0} = {detail.Closing:N0}");
            if (detail.MatchedInternal > 0) ImGui.TextWrapped($"{detail.MatchedInternal:N0} units matched to confirmed transfers within these accounts; excluded from gained/lost.");
            foreach (var b in periodBatches.Where(b => b.Changes.Any(c => c.Key == key)).Take(12))
                ImGui.TextWrapped($"{b.At.ToLocalTime():MMM d HH:mm} · {b.Name} · {string.Join(", ", b.Changes.Where(c => c.Key == key).Select(c => Signed(c.Delta) + (c.Baseline ? " baseline" : " unclassified")))}");
        }
    }
    private void DrawLists()
    {
        var p = plugin.Config.Ledger;
        var saved = p.Lists.FirstOrDefault(l => l.Id == p.SelectedList);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##LedgerList", saved?.Name ?? "All items / custom filter"))
        {
            if (ImGui.Selectable("All items", saved == null)) { p.SelectedList = null; p.Query = ""; page = 0; plugin.Save(); }
            foreach (var list in p.Lists) if (ImGui.Selectable($"{list.Name}##{list.Id}", saved == list)) { p.SelectedList = list.Id; p.Query = list.Query; page = 0; plugin.Save(); }
            ImGui.EndCombo();
        }
        var query = p.Query;
        if (TraderStyle.SearchField("##LedgerItemsSearch", "Comma-separated items, e.g. ceruleum, coke, sap…", ref query)) { p.Query = query; page = 0; plugin.Save(); }
        if (saved != null && p.Query != saved.Query) ImGui.TextDisabled("List has unsaved filter changes.");
        if (TraderStyle.SecondaryButton("Save as new list")) { listName = ""; ImGui.OpenPopup("Ledger list name"); }
        if (saved != null)
        {
            TraderStyle.NextAction(140);
            if (TraderStyle.SecondaryButton("Update list")) { saved.Query = p.Query; plugin.Save(); }
            TraderStyle.NextAction(110);
            if (TraderStyle.SecondaryButton("Rename list")) { listName = saved.Name; ImGui.OpenPopup("Rename ledger list"); }
            TraderStyle.NextAction(110);
            if (TraderStyle.ConfirmButton("LedgerDelete", "Delete list", "Delete this saved list?", "Only the shortcut is removed. All recorded item history remains available.", "Delete list"))
            { p.Lists.Remove(saved); p.SelectedList = null; plugin.Save(); }
        }
        EditListPopup("Ledger list name", false); EditListPopup("Rename ledger list", true);
    }
    private void EditListPopup(string title, bool rename)
    {
        if (!ImGui.BeginPopup(title)) return;
        var p = plugin.Config.Ledger;
        ImGui.InputText("Name", ref listName, 80);
        var name = listName.Trim(); var target = p.Lists.FirstOrDefault(l => l.Id == p.SelectedList);
        var duplicate = p.Lists.Any(l => (!rename || l != target) && l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (duplicate) ImGui.TextColored(TraderStyle.Gold, "A list already uses this name.");
        ImGui.BeginDisabled(name.Length == 0 || duplicate || rename && target == null);
        if (TraderStyle.PrimaryButton("Save list"))
        {
            if (rename) target!.Name = name;
            else { var list = new SavedItemSearch { Name = name, Query = p.Query }; p.Lists.Add(list); p.SelectedList = list.Id; }
            plugin.Save(); ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled(); ImGui.SameLine(); if (TraderStyle.SecondaryButton("Cancel")) ImGui.CloseCurrentPopup(); ImGui.EndPopup();
    }
}
