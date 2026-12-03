using System.Numerics;
using AsheTrader.Workflow;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private sealed record ProviderRow(ulong Id, string Name, string World, string Account, string Company,
        bool Selected, bool Published, string State, string Detail, bool Attention, string Items);
    private sealed record ProviderListEntry(string World, ProviderRow? Character);
    private ProviderRow[] providerRows = [];
    private ProviderRow[] matchingProviders = [];
    private ProviderListEntry[] providerEntries = [];
    private long nextProviderRows;
    private bool providerReadinessRequested;
    private ulong[]? removingProviders;
    private ulong? providerDetails;

    private string SupplyItemName(FriendSupplyItem item)
    {
        supplyNames ??= Plugin.DataManager.GetExcelSheet<Item>().Where(x => x.RowId > 1 && !x.Name.IsEmpty)
            .ToDictionary(x => x.RowId, x => x.Name.ToString());
        return (supplyNames.GetValueOrDefault(item.ItemId) ?? $"Item {item.ItemId}") + (item.HighQuality ? " HQ" : "");
    }

    private void RebuildProviderRows()
    {
        var profile = plugin.Friends.Supply;
        var selected = profile.Providers.ToHashSet();
        var published = stockPublishedProfile?.Providers.ToHashSet() ?? [];
        var checks = plugin.Workflow.ProviderChecks;
        var characters = plugin.Config.Characters.Where(c => c.ContentId != 0).GroupBy(c => c.ContentId).ToDictionary(g => g.Key, g => g.First());
        providerRows = characters.Keys.Concat(selected).Concat(published).Distinct().Select(id =>
        {
            var character = characters.GetValueOrDefault(id);
            var check = checks.GetValueOrDefault(id);
            var state = character == null ? "Not in roster" : check == null ? "Not checked" : !check.Registered ? "Not in AR" : check.CacheReady ? "Cache ready" : "Cache missing";
            var items = profile.Items.Where(i => (i.Providers ?? profile.Providers).Contains(id)).ToArray();
            var defaults = items.Count(i => i.Providers == null);
            var overrides = items.Length - defaults;
            var summary = !selected.Contains(id) ? "Not selected" : items.Length == 0 ? "No items assigned" : $"{defaults} default · {overrides} custom items";
            return new ProviderRow(id, character?.Name ?? "Unavailable character", character?.World ?? "Unavailable",
                string.IsNullOrWhiteSpace(character?.AccountLabel) ? $"Service account {character?.ServiceAccount ?? 0}" : character.AccountLabel,
                character?.FreeCompanyName ?? "", selected.Contains(id), published.Contains(id), state,
                check?.Detail ?? "Refresh characters & cache to check registration and cached inventory. Unknown is not zero stock.",
                character == null || check is { CacheReady: false }, summary);
        }).OrderBy(c => c.World).ThenBy(c => c.Name).ToArray();
        var query = plugin.Config.Ui.ProviderSearch.Trim();
        var filter = plugin.Config.Ui.ProviderFilter;
        matchingProviders = providerRows.Where(c => (query.Length == 0 || $"{c.Name} {c.World} {c.Company} {c.Account}".Contains(query, StringComparison.OrdinalIgnoreCase))
            && (filter != 1 || c.Selected) && (filter != 2 || c.Attention || c.State == "Not checked")).ToArray();
        providerEntries = matchingProviders.GroupBy(c => c.World).SelectMany(g =>
            new[] { new ProviderListEntry(g.Key, null) }.Concat(plugin.Config.Ui.CollapsedProviderWorlds.Contains(g.Key)
                ? [] : g.Select(c => new ProviderListEntry(g.Key, c)))).ToArray();
        nextProviderRows = Environment.TickCount64 + 500;
    }

    private void SaveProviderSelection()
    {
        nextProviderRows = 0;
        plugin.QueueAction(plugin.Friends.SaveSupplyDraft);
    }

    private void SelectProviders(IEnumerable<ulong> ids)
    {
        plugin.Friends.Supply.Providers = plugin.Friends.Supply.Providers.Concat(ids).Where(id => id != 0).Distinct().ToList();
        SaveProviderSelection();
    }

    private void PreviewProviderRemoval(IEnumerable<ulong> ids)
    {
        removingProviders = ids.Distinct().Where(plugin.Friends.Supply.Providers.Contains).ToArray();
    }

    private void DrawSupplyProviders()
    {
        var profile = plugin.Friends.Supply;
        var prefs = plugin.Config.Ui;
        if (!providerReadinessRequested && plugin.Workflow.CanStartFriendDelivery && !plugin.Friends.Busy && plugin.Friends.Active == null)
        {
            providerReadinessRequested = true;
            plugin.QueueAction(plugin.Workflow.RefreshProviderReadiness);
        }
        if (Environment.TickCount64 >= nextProviderRows) RebuildProviderRows();
        var client = plugin.Store.Publisher?.Name;
        if (string.IsNullOrWhiteSpace(client)) client = plugin.Config.Workflow.PeerName;
        ImGui.BeginDisabled(plugin.Workflow.CheckingProviders || !plugin.Workflow.CanStartFriendDelivery);
        if (TraderStyle.SecondaryButton("Refresh characters & cache")) plugin.QueueAction(plugin.Workflow.RefreshProviderReadiness);
        TraderStyle.Tooltip($"This client: {client}. Characters come from its AutoRetainer; each client manages its own stock.");
        ImGui.EndDisabled();
        TraderStyle.NextAction("Help"); StoreHelp("ProviderHelp", "Default providers and item overrides",
            "Selected characters supply every item using default providers. Custom item lists are subsets of these characters; adding a provider does not add it to custom lists. Removal previews affected items and removes that character from custom lists too. Publishing is blocked if any item has no provider. Cache readiness is advisory, not live stock or travel verification.");
        if (plugin.Workflow.CheckingProviders) ImGui.TextDisabled("Checking cached inventory… no characters will log in.");
        else if (plugin.Workflow.ProvidersCheckedAt is { } checkedAt)
        {
            TraderStyle.NextAction(170); ImGui.TextDisabled($"Refreshed {checkedAt.ToLocalTime():t}");
            TraderStyle.Tooltip(plugin.Workflow.ProviderRefreshStatus);
        }

        var search = prefs.ProviderSearch;
        if (TraderStyle.SearchField("##ProviderSearch", "Search characters, worlds, accounts or FCs", ref search))
        { prefs.ProviderSearch = search; plugin.Save(); RebuildProviderRows(); }
        var filter = prefs.ProviderFilter;
        ImGui.SetNextItemWidth(TraderStyle.Px(190));
        if (ImGui.Combo("##ProviderFilter", ref filter, "All characters\0Selected\0Needs attention\0"))
        { prefs.ProviderFilter = filter; plugin.Save(); RebuildProviderRows(); }
        TraderStyle.NextAction("Select matching");
        if (TraderStyle.SmallAction("Select matching")) SelectProviders(matchingProviders.Where(c => c.State != "Not in roster").Select(c => c.Id));
        TraderStyle.NextAction("Clear matching");
        if (TraderStyle.SmallAction("Clear matching")) PreviewProviderRemoval(matchingProviders.Select(c => c.Id));
        var selectedCount = profile.Providers.Distinct().Count();
        var worlds = providerRows.Where(c => profile.Providers.Contains(c.Id)).Select(c => c.World).Distinct().Count();
        var customCount = profile.Items.Count(i => i.Providers != null);
        ImGui.TextWrapped($"{selectedCount} selected · {worlds} worlds · {customCount} custom item rules · {matchingProviders.Length} shown");
        DrawProviderRemoval();
        DrawProviderDetails();

        // Fixed-height virtual rows keep large rosters cheap, while the list uses the remaining window.
        var height = Math.Max(TraderStyle.Px(180), ImGui.GetContentRegionAvail().Y - TraderStyle.Px(54));
        if (ImGui.BeginChild("ProviderRoster", new Vector2(0, height), true))
        {
            if (providerEntries.Length == 0) TraderStyle.EmptyState("No matching characters", "Change your filters or refresh AutoRetainer characters.");
            var compactRows = ImGui.GetContentRegionAvail().X < TraderStyle.Px(650);
            var rowHeight = ProviderRowHeight(compactRows) + TraderStyle.Px(6);
            var start = Math.Max(0, (int)(ImGui.GetScrollY() / rowHeight) - 1);
            var end = Math.Min(providerEntries.Length, start + (int)(height / rowHeight) + 3);
            start = Math.Min(start, providerEntries.Length);
            var origin = ImGui.GetCursorPosY();
            if (start > 0) ImGui.Dummy(new(0, start * rowHeight - ImGui.GetStyle().ItemSpacing.Y));
            for (var i = start; i < end; i++)
            {
                ImGui.SetCursorPosY(origin + i * rowHeight);
                var entry = providerEntries[i];
                if (entry.Character is { } row) DrawProviderRow(row, compactRows);
                else DrawProviderWorld(entry.World);
            }
            ImGui.SetCursorPosY(origin + providerEntries.Length * rowHeight);
            ImGui.Dummy(new(0, 1));
        }
        ImGui.EndChild();
        if (stockPublishedProfile != null)
        {
            if (TraderStyle.ConfirmButton("RestoreProviders", "Restore published providers…", "Restore published providers?",
                "Restore character selections and provider rules for existing items. Keep your item list, prices, name and meeting point. New item overrides keep only restored providers.", "Restore"))
            { profile.RestoreProviders(stockPublishedProfile); SaveProviderSelection(); }
            TraderStyle.Tooltip("Restores only provider selections. Changes remain a draft until published.");
        }
    }

    private void DrawProviderWorld(string world)
    {
        ImGui.PushID(world);
        var prefs = plugin.Config.Ui;
        var collapsed = prefs.CollapsedProviderWorlds.Contains(world);
        if (TraderStyle.SmallAction(collapsed ? ">##Expand" : "v##Collapse"))
        {
            if (collapsed) prefs.CollapsedProviderWorlds.Remove(world); else prefs.CollapsedProviderWorlds.Add(world);
            plugin.Save(); nextProviderRows = 0;
        }
        ImGui.SameLine();
        var matching = matchingProviders.Where(c => c.World == world).ToArray();
        var count = matching.Count(c => plugin.Friends.Supply.Providers.Contains(c.Id));
        var all = count == matching.Length;
        if (ImGui.Checkbox("##World", ref all))
        {
            if (all) SelectProviders(matching.Where(c => c.State != "Not in roster").Select(c => c.Id));
            else PreviewProviderRemoval(matching.Select(c => c.Id));
        }
        if (count > 0 && count < matching.Length)
        {
            var min = ImGui.GetItemRectMin(); var size = ImGui.GetFrameHeight();
            ImGui.GetWindowDrawList().AddLine(min + new Vector2(size * .25f, size * .5f), min + new Vector2(size * .75f, size * .5f), ImGui.GetColorU32(TraderStyle.Accent), TraderStyle.Px(2));
        }
        TraderStyle.Tooltip("Select or clear matching characters in this world. Hidden search/filter results are unchanged.");
        ImGui.SameLine(); ImGui.TextColored(TraderStyle.Accent, $"{world} · {count}/{matching.Length} selected");
        ImGui.PopID();
    }

    private static string ProviderFit(string value, float width)
    {
        if (ImGui.CalcTextSize(value).X <= width) return value;
        while (value.Length > 0 && ImGui.CalcTextSize(value + "…").X > width) value = value[..^1];
        return value + "…";
    }

    private static float ProviderRowHeight(bool compact) => ImGui.GetTextLineHeight() * (compact ? 3 : 2) + TraderStyle.Px(18);

    private void DrawProviderRow(ProviderRow row, bool compact)
    {
        ImGui.PushID(row.Id.ToString());
        var selected = plugin.Friends.Supply.Providers.Contains(row.Id);
        var p = ImGui.GetCursorScreenPos(); var width = ImGui.GetContentRegionAvail().X;
        var mainWidth = Math.Max(TraderStyle.Px(100), width - ImGui.CalcTextSize("Items").X - TraderStyle.Px(64));
        var rowHeight = ProviderRowHeight(compact);
        ImGui.BeginDisabled(!selected && row.State == "Not in roster");
        if (ImGui.InvisibleButton("##SelectProvider", new(mainWidth, rowHeight)))
        { if (selected) PreviewProviderRemoval([row.Id]); else SelectProviders([row.Id]); }
        ImGui.EndDisabled();
        var hovered = ImGui.IsItemHovered();
        TraderStyle.Tooltip($"{row.Name}@{row.World}\n{row.Account}{(row.Company.Length > 0 ? $" · FC: {row.Company}" : "")}\n{row.Detail}\nCharacter ID: {row.Id}");
        var draw = ImGui.GetWindowDrawList();
        if (selected || hovered)
        {
            draw.AddRectFilled(p, p + new Vector2(mainWidth, rowHeight), ImGui.GetColorU32(selected ? TraderStyle.Elevated : TraderStyle.Surface), TraderStyle.Px(10));
            var inset = new Vector2(TraderStyle.Px(.5f));
            draw.AddRect(p + inset, p + new Vector2(mainWidth, rowHeight) - inset,
                ImGui.GetColorU32(selected ? TraderStyle.Accent : TraderStyle.Border), TraderStyle.Px(10), ImDrawFlags.None, TraderStyle.Px(1));
        }
        var box = p + new Vector2(TraderStyle.Px(8), (rowHeight - TraderStyle.Px(18)) * .5f);
        draw.AddRect(box, box + new Vector2(TraderStyle.Px(18)), ImGui.GetColorU32(selected ? TraderStyle.Accent : TraderStyle.Muted), TraderStyle.Px(3));
        if (selected)
        {
            draw.AddLine(box + new Vector2(TraderStyle.Px(3), TraderStyle.Px(9)), box + new Vector2(TraderStyle.Px(7), TraderStyle.Px(13)), ImGui.GetColorU32(TraderStyle.Accent), TraderStyle.Px(2));
            draw.AddLine(box + new Vector2(TraderStyle.Px(7), TraderStyle.Px(13)), box + new Vector2(TraderStyle.Px(15), TraderStyle.Px(4)), ImGui.GetColorU32(TraderStyle.Accent), TraderStyle.Px(2));
        }
        var textX = TraderStyle.Px(36);
        var statusWidth = ImGui.CalcTextSize("Removed · draft").X + TraderStyle.Px(16);
        var lineHeight = ImGui.GetTextLineHeight();
        var state = selected != row.Published ? selected ? "Added · draft" : "Removed · draft" : selected ? "Published" : "";
        var statusTone = row.Attention ? TraderStyle.Gold : row.State == "Cache ready" ? TraderStyle.Success : TraderStyle.Muted;
        draw.AddText(p + new Vector2(textX, TraderStyle.Px(6)), ImGui.GetColorU32(TraderStyle.Text), ProviderFit(row.Name, mainWidth - textX - (compact ? TraderStyle.Px(8) : statusWidth)));
        var subtitle = row.Company.Length > 0 ? $"{row.Company} · {row.Items}" : row.Items;
        if (compact)
        {
            draw.AddText(p + new Vector2(textX, TraderStyle.Px(6) + lineHeight), ImGui.GetColorU32(statusTone),
                ProviderFit(row.State + (state.Length > 0 ? " · " + state : ""), mainWidth - textX - TraderStyle.Px(8)));
            draw.AddText(p + new Vector2(textX, TraderStyle.Px(6) + lineHeight * 2), ImGui.GetColorU32(TraderStyle.Muted), ProviderFit(subtitle, mainWidth - textX - TraderStyle.Px(8)));
        }
        else
        {
            draw.AddText(p + new Vector2(mainWidth - statusWidth, TraderStyle.Px(6)), ImGui.GetColorU32(statusTone), row.State);
            draw.AddText(p + new Vector2(textX, TraderStyle.Px(6) + lineHeight), ImGui.GetColorU32(TraderStyle.Muted), ProviderFit(subtitle, mainWidth - textX - statusWidth));
            draw.AddText(p + new Vector2(mainWidth - statusWidth, TraderStyle.Px(6) + lineHeight), ImGui.GetColorU32(selected != row.Published ? TraderStyle.Gold : TraderStyle.Muted), state);
        }
        ImGui.SameLine();
        if (TraderStyle.SmallAction("Items")) providerDetails = row.Id;
        ImGui.PopID();
    }

    private void DrawProviderRemoval()
    {
        // Row controls have their own IDs. Open the shared modal on the following draw.
        if (removingProviders is { Length: > 0 }) ImGui.OpenPopup("Provider removal review");
        ImGui.SetNextWindowSize(new(TraderStyle.Px(480), 0), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal("Provider removal review", ImGuiWindowFlags.AlwaysAutoResize)) return;
        var ids = removingProviders ?? [];
        var impact = plugin.Friends.Supply.PreviewProviderRemoval(ids);
        TraderStyle.Section($"Remove {ids.Length} provider(s)?", $"{impact.Affected.Count} items affected · {impact.WithoutProviders.Count} would have no provider");
        ImGui.TextWrapped("Removes these characters from the default list and custom item lists. Published stock stays unchanged until you publish.");
        if (ImGui.BeginChild("AffectedItems", new(0, TraderStyle.Px(Math.Clamp(impact.Affected.Count * 30, 60, 220))), true))
            foreach (var item in impact.Affected)
                ImGui.TextColored(impact.WithoutProviders.Contains(item) ? TraderStyle.Gold : TraderStyle.Text,
                    SupplyItemName(item) + (impact.WithoutProviders.Contains(item) ? " · no provider remains" : ""));
        ImGui.EndChild();
        if (impact.WithoutProviders.Count > 0) ImGui.TextWrapped("Assign another provider to those items before publishing.");
        if (TraderStyle.DangerButton("Remove from draft"))
        { plugin.Friends.Supply.RemoveProviders(ids); removingProviders = null; SaveProviderSelection(); ImGui.CloseCurrentPopup(); }
        TraderStyle.NextAction("Keep providers"); if (TraderStyle.SecondaryButton("Keep providers")) { removingProviders = null; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }

    private void DrawProviderDetails()
    {
        if (providerDetails is not { } id) return;
        ImGui.OpenPopup("Provider item details");
        ImGui.SetNextWindowSize(new(TraderStyle.Px(430), 0), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal("Provider item details", ImGuiWindowFlags.AlwaysAutoResize)) return;
        TraderStyle.Section(providerRows.FirstOrDefault(c => c.Id == id)?.Name ?? "Provider", "Select an item to edit its provider rules.");
        var profile = plugin.Friends.Supply;
        var items = profile.Items.Where(i => (i.Providers ?? profile.Providers).Contains(id)).ToArray();
        if (ImGui.BeginChild("ProviderItems", new(0, TraderStyle.Px(220)), true))
        {
            if (items.Length == 0) ImGui.TextWrapped("No items assigned in this draft.");
            foreach (var item in items)
                if (ImGui.Selectable($"{SupplyItemName(item)} · {(item.Providers == null ? "default" : "custom")}##{item.ItemId}-{item.HighQuality}"))
                { selectedSupplyItem = (item.ItemId, item.HighQuality); stockView = 0; plugin.Config.Ui.StockView = 0; plugin.Save(); providerDetails = null; ImGui.CloseCurrentPopup(); }
        }
        ImGui.EndChild();
        if (TraderStyle.SecondaryButton("Close")) { providerDetails = null; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }
}
