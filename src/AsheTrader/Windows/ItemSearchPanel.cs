using System.Globalization;
using System.Numerics;
using System.Text;
using AsheTrader.Core.Search;
using AsheTrader.Workflow;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

/// <summary>Read-only inventory lookup; remains available while transfers are running.</summary>
internal sealed class ItemSearchPanel(Plugin plugin)
{
    private const int PageSize = 100;
    private string query = plugin.Config.ItemSearch.LastQuery;
    private bool restoreSearch = true;
    private Guid savedId;
    private Guid editingId;
    private string savedName = "";
    private string savedQuery = "";
    private string saveError = "";
    private SavedItemSearch? deletedSearch;
    private long searchAfter;
    private bool searchPending;
    private uint selectedItem;
    private int resultPage;
    private bool sortByQuantity = plugin.Config.ItemSearch.LargestFirst;
    private string notice = "";
    private string displayedQuery = "";
    private IReadOnlyList<ItemSearchRow>? displayedRows;
    private IReadOnlyList<ItemSearchRow> sortedRows = [];
    private ItemSearchRow? locationSource;
    private IReadOnlyList<ItemSearchCharacterStock> locationRows = [];
    private int locationPage;

    internal void Draw()
    {
        if (restoreSearch)
        {
            restoreSearch = false;
            savedId = plugin.Config.ItemSearch.Saved.FirstOrDefault(x => x.Query == query)?.Id ?? Guid.Empty;
            if (query.Length > 0) SubmitSearch();
        }
        var view = plugin.Workflow.ItemSearch;
        if (ImGui.BeginChild("ItemSearchPage", new Vector2(0, 0)))
        {
            DrawSearch(view);
            if (notice.Length > 0)
            {
                UiTone.Wrapped(UiTone.Good, notice);
                if (deletedSearch is { } deleted)
                {
                    if (TraderStyle.SmallAction("Undo deletion"))
                    {
                        plugin.Config.ItemSearch.Saved.Add(deleted);
                        plugin.Save(); deletedSearch = null; notice = "Saved search restored.";
                    }
                    ImGui.SameLine();
                }
                if (TraderStyle.SmallAction("Dismiss##searchNotice")) { notice = ""; deletedSearch = null; }
            }
            if (!string.IsNullOrWhiteSpace(view.Error)) UiTone.Wrapped(UiTone.Warning, view.Error);

            if (!ReferenceEquals(displayedRows, view.Rows))
            {
                displayedRows = view.Rows;
                SortRows();
                if (displayedQuery != view.Query) resultPage = 0;
                displayedQuery = view.Query;
                if (!view.Busy && sortedRows.All(row => row.ItemId != selectedItem)) selectedItem = 0;
            }
            if (TraderStyle.BeginSurface("InventoryResults"))
            {
                if (view.Query.Length == 0)
                    DrawIntroduction();
                else if (view.Rows.Count == 0)
                    DrawEmpty(view);
                else
                {
                    var selected = view.Rows.FirstOrDefault(row => row.ItemId == selectedItem);
                    var split = selected != null && ImGui.GetContentRegionAvail().X >= TraderStyle.Px(950);
                    if (split && ImGui.BeginTable("SearchSplit", 2, ImGuiTableFlags.SizingStretchProp))
                    {
                        ImGui.TableSetupColumn("Results", ImGuiTableColumnFlags.WidthStretch, 1.2f);
                        ImGui.TableSetupColumn("Locations", ImGuiTableColumnFlags.WidthStretch, 1);
                        ImGui.TableNextRow(); ImGui.TableNextColumn();
                        DrawResults(view, true);
                        ImGui.TableNextColumn();
                        if (view.Rows.FirstOrDefault(row => row.ItemId == selectedItem) is { } current) DrawLocations(current, view, true);
                        ImGui.EndTable();
                    }
                    else
                    {
                        // Narrow windows give the selected item the entire workspace.
                        // Returning retains the search, sorting and result page.
                        if (selected != null) DrawLocations(selected, view, false);
                        else DrawResults(view, false);
                    }
                }
            }
            TraderStyle.EndSurface();
        }
        ImGui.EndChild();

        if (searchPending && Environment.TickCount64 >= searchAfter) SubmitSearch();
    }

    private void DrawSearch(ItemSearchView view)
    {
        ImGui.BeginGroup();
        {
            ImGui.SetNextItemWidth(-1);
            var previous = query;
            var entered = TraderStyle.SearchField("##itemSearchQuery", "Search items… e.g. coke, ceruleum, hardened sap", ref query, ItemSearchQuery.MaximumQueryLength,
                ImGuiInputTextFlags.EnterReturnsTrue);
            if (previous != query)
            {
                searchPending = true;
                searchAfter = Environment.TickCount64 + 600;
                notice = "";
            }
            if (entered) SubmitSearch();
            ImGui.BeginDisabled(string.IsNullOrWhiteSpace(query.Trim().Trim(',')));
            if (TraderStyle.PrimaryButton(view.Query == query && view.Query.Length > 0 ? "Refresh results" : "Search items"))
                SubmitSearch();
            ImGui.EndDisabled();
            TraderStyle.NextAction(250);
            DrawSavedSearches();
            TraderStyle.NextAction("Save list");
            ImGui.BeginDisabled(string.IsNullOrWhiteSpace(query.Trim().Trim(',')));
            if (TraderStyle.SecondaryButton("Save list")) OpenSave(false);
            ImGui.EndDisabled();
            if (view.Busy)
            {
                TraderStyle.NextAction("Cancel");
                if (TraderStyle.SecondaryButton("Cancel"))
                {
                    searchPending = false;
                    plugin.QueueAction(plugin.Workflow.CancelItemSearch);
                }
            }
            else if (query.Length > 0)
            {
                TraderStyle.NextAction("Clear");
                if (TraderStyle.SecondaryButton("Clear")) { query = ""; SubmitSearch(); }
            }
            ImGui.Spacing();
            var incomplete = view.Query.Length > 0 && (SourceIncomplete(view.Local) || view.Paired && SourceIncomplete(view.Remote));
            var sourcesLabel = view.Paired ? plugin.Workflow.Connected ? "Both PC caches" : "Includes offline PC cache" : "This PC's cache";
            TraderStyle.StatusLine(sourcesLabel + (incomplete ? " · partial" : ""), incomplete ? TraderStyle.Gold : TraderStyle.Muted, UiIcon.Clients);
            TraderStyle.NextAction("Cache details");
            if (TraderStyle.SmallAction("Cache details")) ImGui.OpenPopup("SearchSources");
            TraderStyle.NextAction(32);
            TraderStyle.Help("SearchHelp", "Find stock", "Search comma-separated item names; partial names work too. Searches update as you type. Select a result for NQ/HQ quantities, counts per PC, and totals per character across bags, saddlebags and retainers. Save searches as lists for quick access.");
            TraderStyle.DialogSize(540, 380);
            if (ImGui.BeginPopup("SearchSources"))
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
                TraderStyle.Guide("Inventory sources", "Counts come from Allagan Tools. Read time is when Ashe's Trader queried its cache, not when the game inventory was last observed. Counts combine NQ and HQ. A + means more may exist; a dash means no count is available yet.");
                DrawSourceStatus(view.Local, "This PC", view.Busy);
                if (view.Paired) DrawSourceStatus(view.Remote, "Paired PC", view.Busy);
                ImGui.PopTextWrapPos(); ImGui.EndPopup();
            }
            DrawSavePopup();
        }
        ImGui.EndGroup();
        ImGui.Dummy(new(0, TraderStyle.Px(12)));
    }

    private static void DrawSourceStatus(ItemSearchSource? source, string label, bool busy)
    {
        if (source == null)
        {
            UiTone.Wrapped(TraderStyle.Muted, $"{label}: {(busy ? "waiting for cached results..." : "not searched yet")}");
            return;
        }
        var name = string.IsNullOrWhiteSpace(source.Name) ? label : $"{label} / {source.Name}";
        var time = source.RetrievedAt.HasValue ? $" · read {source.RetrievedAt.Value.ToLocalTime():HH:mm:ss}" : "";
        var state = !string.IsNullOrWhiteSpace(source.Error)
            ? source.Locations.Count == 0 ? "unavailable" : "partial results"
            : !source.Complete && busy ? $"searching {source.CheckedItems:N0}/{source.TotalItems:N0}"
            : SourceIncomplete(source) ? "partial results" : "ready";
        UiTone.Wrapped(SourceIncomplete(source) ? UiTone.Warning : TraderStyle.Muted, $"{name}: {state}{time}");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Counts come from Allagan Tools. Read time is when Ashe's Trader queried its cache, not when the game inventory was last observed.");
        if (!string.IsNullOrWhiteSpace(source.Error)) UiTone.Wrapped(UiTone.Warning, source.Error);
        if (source.Warnings.Count > 0)
        {
            ImGui.PushID(label);
            if (ImGui.TreeNode($"{source.Warnings.Count:N0} cache notice{(source.Warnings.Count == 1 ? "" : "s")}"))
            {
                foreach (var warning in source.Warnings) UiTone.Wrapped(UiTone.Warning, warning);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }

    private static void DrawIntroduction()
    {
        TraderStyle.EmptyState("Your stock, in one place", "Search an item or open a saved list to find it across your connected accounts.");
    }

    private static void DrawEmpty(ItemSearchView view)
    {
        if (view.Busy) TraderStyle.Loading("Looking through your items…");
        TraderStyle.EmptyState(view.Busy ? "Results are on the way" : "No matching cached items", view.Busy
            ? "Results appear as each PC answers. You can keep using the plugin."
            : "Try a shorter item name or inspect Cache details for unavailable sources.");
    }

    private void DrawResults(ItemSearchView view, bool split)
    {
        TraderStyle.Guide($"{view.Rows.Count:N0} matching item{(view.Rows.Count == 1 ? "" : "s")}", "Select an item to see where it is stored. Counts combine all cached storage and NQ/HQ quantities. The selected item's details show counts for each PC and character.");
        if (view.Busy) TraderStyle.Loading("Updating counts…");
        if (query != view.Query) UiTone.Wrapped(TraderStyle.Gold, $"Previous results: {view.Query}");
        var partial = SourceIncomplete(view.Local) || view.Paired && SourceIncomplete(view.Remote);
        if (partial) UiTone.Wrapped(UiTone.Warning, "Partial counts: + means more may exist; - means no count is available yet.");
        if (TraderStyle.Toggle("Largest first", ref sortByQuantity))
        {
            SortRows(); resultPage = 0;
            plugin.Config.ItemSearch.LargestFirst = sortByQuantity; plugin.Save();
        }
        TraderStyle.NextAction("Copy results");
        if (TraderStyle.SmallAction("Copy results"))
        {
            CopyResults(view);
            notice = "Item names and cached quantities copied.";
        }
        var pageCount = Math.Max(1, (sortedRows.Count + PageSize - 1) / PageSize);
        resultPage = Math.Clamp(resultPage, 0, pageCount - 1);
        var start = resultPage * PageSize;
        var end = Math.Min(sortedRows.Count, start + PageSize);
        var height = Math.Max(TraderStyle.Px(180), ImGui.GetContentRegionAvail().Y - TraderStyle.Px(65));
        height = Math.Min(height, (end - start + 1) * (ImGui.GetTextLineHeight() + ImGui.GetStyle().CellPadding.Y * 2) + TraderStyle.Px(4));
        var flags = TraderStyle.DataTable | ImGuiTableFlags.ScrollY;
        // Keep names readable in split and small layouts; the detail view always has the per-PC counts.
        var showSources = view.Paired && !split && ImGui.GetContentRegionAvail().X >= TraderStyle.Px(700);
        if (ImGui.BeginTable("ItemSearchMatches", showSources ? 4 : 2, flags, new Vector2(0, height)))
        {
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("On hand", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(115));
            if (showSources)
            {
                ImGui.TableSetupColumn("This PC", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(115));
                ImGui.TableSetupColumn("Paired PC", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(115));
            }
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            for (var index = start; index < end; index++)
            {
                var row = sortedRows[index];
                ImGui.PushID((int)row.ItemId);
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                ItemIcons.Draw(row.ItemId);
                if (ImGui.Selectable($"{row.Name}##item", selectedItem == row.ItemId, ImGuiSelectableFlags.SpanAllColumns))
                    selectedItem = selectedItem == row.ItemId ? 0 : row.ItemId;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{row.Name}\n{QualitySummary(row)}\nSelect to see totals per character.");
                ImGui.TableNextColumn(); Count(row.Total.ToString("N0") + (partial ? "+" : ""), TraderStyle.Accent);
                if (showSources)
                {
                    ImGui.TableNextColumn(); Count(QuantityLabel(row.LocalQuantity, view.Local), TraderStyle.Text);
                    ImGui.TableNextColumn(); Count(QuantityLabel(row.RemoteQuantity, view.Remote), TraderStyle.Text);
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (pageCount > 1)
        {
            ImGui.BeginDisabled(resultPage == 0);
            if (TraderStyle.SmallAction("Previous")) resultPage--;
            ImGui.EndDisabled(); ImGui.SameLine();
            ImGui.TextUnformatted($"{start + 1:N0}-{end:N0} of {sortedRows.Count:N0}"); ImGui.SameLine();
            ImGui.BeginDisabled(resultPage + 1 >= pageCount);
            if (TraderStyle.SmallAction("Next")) resultPage++;
            ImGui.EndDisabled();
        }
    }

    private void DrawLocations(ItemSearchRow row, ItemSearchView view, bool split)
    {
        var height = Math.Max(TraderStyle.Px(360), ImGui.GetContentRegionAvail().Y - TraderStyle.Px(12));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, TraderStyle.Surface);
        if (ImGui.BeginChild("SelectedItemLocations", new(0, height)))
        {
            if (TraderStyle.SecondaryButton(split ? "Close details" : "Back to results")) selectedItem = 0;
            ImGui.Spacing();
            TraderStyle.Section(row.Name);
            var partial = SourceIncomplete(view.Local) || view.Paired && SourceIncomplete(view.Remote);
            TraderStyle.Metric(UiIcon.Items, $"{row.Total:N0}" + (partial ? "+" : ""), "On hand · " + QualitySummary(row));
            if (partial) UiTone.Wrapped(TraderStyle.Gold, "Partial counts · more may exist");
            if (view.Paired && ImGui.BeginTable("ItemSourceTotals", 2, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextColumn(); ImGui.TextColored(TraderStyle.Muted, "This PC");
                ImGui.TextUnformatted(QuantityLabel(row.LocalQuantity, view.Local));
                ImGui.TableNextColumn(); ImGui.TextColored(TraderStyle.Muted, "Paired PC");
                ImGui.TextUnformatted(QuantityLabel(row.RemoteQuantity, view.Remote));
                ImGui.EndTable();
            }
            ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
            // One total per character, including bags, saddlebags and all retainers.
            if (!ReferenceEquals(locationSource, row))
            {
                if (locationSource?.ItemId != row.ItemId) locationPage = 0;
                locationSource = row;
                locationRows = ItemSearchAggregation.ByCharacter(row);
            }
            TraderStyle.Guide($"{locationRows.Count:N0} character{(locationRows.Count == 1 ? "" : "s")}", "Each character total includes bags, saddlebags and all retainers. Hover a total for NQ/HQ details. The source labels identify which PC reported that character's stock.");
            TraderStyle.Pagination("LocationPages", locationRows.Count, 50, ref locationPage);
            if (ImGui.BeginTable("StorageLocations", 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY,
                    new Vector2(0, Math.Max(TraderStyle.Px(70), ImGui.GetContentRegionAvail().Y))))
            {
                ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("On hand", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(110));
                ImGui.TableSetupScrollFreeze(0, 1); ImGui.TableHeadersRow();
                foreach (var location in locationRows.Skip(locationPage * 50).Take(50))
                {
                    ImGui.TableNextRow(); ImGui.TableNextColumn();
                    UiTone.Wrapped(TraderStyle.Text, location.CharacterName);
                    if (!string.IsNullOrWhiteSpace(location.World)) UiTone.Wrapped(TraderStyle.Muted, location.World);
                    if (view.Paired) UiTone.Wrapped(TraderStyle.Muted, location.Sources);
                    ImGui.TableNextColumn();
                    Count($"{location.Total:N0}", TraderStyle.Accent);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"All cached storage combined\nNQ {location.NormalQuality:N0} · HQ {location.HighQuality:N0}"
                            + (location.OtherQuality > 0 ? $" · Special {location.OtherQuality:N0}" : ""));
                }
                ImGui.EndTable();
            }
        }
        ImGui.EndChild(); ImGui.PopStyleColor();
    }

    private void SortRows() => sortedRows = sortByQuantity
        ? (displayedRows ?? []).OrderByDescending(row => row.Total).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray()
        : (displayedRows ?? []).OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    private void SubmitSearch()
    {
        searchPending = false;
        resultPage = 0;
        notice = "";
        deletedSearch = null;
        var submitted = query;
        if (plugin.Config.ItemSearch.LastQuery != submitted)
        {
            plugin.Config.ItemSearch.LastQuery = submitted;
            plugin.Save();
        }
        plugin.QueueAction(() => plugin.Workflow.SearchItems(submitted));
    }

    private static void Count(string text, Vector4 color)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X));
        ImGui.TextColored(color, text);
    }

    private void DrawSavedSearches()
    {
        var selected = plugin.Config.ItemSearch.Saved.FirstOrDefault(x => x.Id == savedId);
        var label = selected == null ? "Saved lists" : selected.Name + (selected.Query != query ? " (edited)" : "");
        ImGui.SetNextItemWidth(Math.Min(TraderStyle.Px(250), ImGui.GetContentRegionAvail().X));
        if (ImGui.BeginCombo("##savedSearches", label))
        {
            if (plugin.Config.ItemSearch.Saved.Count == 0) ImGui.TextDisabled("Use Save list to keep a search here.");
            foreach (var search in plugin.Config.ItemSearch.Saved.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                ImGui.PushID(search.Id.ToString());
                if (ImGui.Selectable(search.Name, search.Id == savedId))
                {
                    savedId = search.Id; query = search.Query; SubmitSearch();
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(search.Query);
                ImGui.PopID();
            }
            ImGui.EndCombo();
        }
        if (selected != null)
        {
            TraderStyle.NextAction("Edit list");
            if (TraderStyle.SecondaryButton("Edit list")) OpenSave(true);
        }
    }

    private void OpenSave(bool edit)
    {
        var selected = plugin.Config.ItemSearch.Saved.FirstOrDefault(x => x.Id == savedId);
        editingId = edit && selected != null ? selected.Id : Guid.Empty;
        savedName = edit && selected != null ? selected.Name : "";
        savedQuery = query;
        saveError = "";
        ImGui.OpenPopup("Save search list");
    }

    private void DrawSavePopup()
    {
        ImGui.SetNextWindowSize(new Vector2(TraderStyle.Px(420), 0), ImGuiCond.Appearing);
        if (!ImGui.BeginPopup("Save search list", ImGuiWindowFlags.AlwaysAutoResize)) return;
        var existing = plugin.Config.ItemSearch.Saved.FirstOrDefault(x => x.Id == editingId);
        TraderStyle.Section(existing == null ? "Save a search list" : "Edit saved search");
        ImGui.TextUnformatted("List name"); ImGui.SetNextItemWidth(-1);
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.InputTextWithHint("##savedName", "Workshop supplies", ref savedName, 80);
        TraderStyle.Guide("Items to search", "Comma-separated names; partial names work too."); ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##savedQuery", "coke, ceruleum, hardened sap", ref savedQuery, ItemSearchQuery.MaximumQueryLength);
        if (saveError.Length > 0) UiTone.Wrapped(UiTone.Warning, saveError);
        if (TraderStyle.PrimaryButton(existing == null ? "Save list" : "Update list"))
        {
            var name = savedName.Trim();
            try
            {
                if (name.Length == 0) throw new ArgumentException("Give this list a name.");
                if (ItemSearchQuery.Parse(savedQuery).Count == 0) throw new ArgumentException("Add at least one item name.");
                if (plugin.Config.ItemSearch.Saved.Any(x => x.Id != editingId && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("That list name is already in use. Choose another name.");
                var saved = existing ?? new SavedItemSearch();
                saved.Name = name; saved.Query = savedQuery;
                if (existing == null) plugin.Config.ItemSearch.Saved.Add(saved);
                savedId = saved.Id; query = savedQuery; plugin.Save(); SubmitSearch(); notice = $"Saved {name}.";
                ImGui.CloseCurrentPopup();
            }
            catch (ArgumentException ex) { saveError = ex.Message; }
        }
        ImGui.SameLine();
        if (TraderStyle.SecondaryButton("Cancel")) ImGui.CloseCurrentPopup();
        if (existing != null)
        {
            ImGui.Separator();
            if (TraderStyle.DangerButton("Delete saved list"))
            {
                plugin.Config.ItemSearch.Saved.Remove(existing); deletedSearch = existing; savedId = Guid.Empty;
                plugin.Save(); notice = $"Deleted {existing.Name}."; ImGui.CloseCurrentPopup();
            }
        }
        ImGui.EndPopup();
    }

    private static string QualitySummary(ItemSearchRow row) => $"NQ {row.NormalQuality:N0} · HQ {row.HighQuality:N0}"
        + (row.OtherQuality > 0 ? $" · Special {row.OtherQuality:N0}" : "");

    private static bool SourceIncomplete(ItemSearchSource? source) => source == null || !source.Complete
        || !string.IsNullOrWhiteSpace(source.Error) || source.Warnings.Count > 0;

    private static string QuantityLabel(ulong quantity, ItemSearchSource? source) => SourceIncomplete(source)
        ? quantity == 0 ? "-" : $"{quantity:N0}+"
        : quantity.ToString("N0");

    private void CopyResults(ItemSearchView view)
    {
        var text = new StringBuilder("Item\tTotal\tNQ\tHQ\tSpecial\tThis PC\tPaired PC\n");
        foreach (var row in sortedRows)
        {
            text.Append(row.Name.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' '));
            foreach (var quantity in new[] { row.Total, row.NormalQuality, row.HighQuality, row.OtherQuality, row.LocalQuantity, row.RemoteQuantity })
                text.Append('\t').Append(quantity.ToString(CultureInfo.InvariantCulture));
            text.AppendLine();
        }
        ImGui.SetClipboardText(text.ToString());
    }
}
