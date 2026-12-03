using System.Numerics;
using AsheTrader.Core.Store;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private StoreKey? accessFriend;
    private StoreSource? accessSource;
    private StoreAccess? accessOwner;
    private FriendGrant? originalAccess;
    private readonly HashSet<FriendAllowedItem> allowedItems = [];
    private StoreStockItem[] accessItems = [], matchingAccessItems = [];
    private bool accessOpen, accessSaving, accessReview;
    private long accessSaveVersion;
    private int accessLevel, accessScope, accessItemPage;
    private string accessFilter = "", accessSavedMessage = "";
    private readonly Dictionary<(string, string), string> accessItemSummaries = [];
    private FriendGrant[]? accessSummaryGrants;
    private StoreManagement? accessSummaryManagement;

    private string FriendItemSummary(string friend, string source, FriendAllowedItem[] items, StoreStockItem[] stock)
    {
        if (!ReferenceEquals(accessSummaryGrants, plugin.Friends.Grants) || !ReferenceEquals(accessSummaryManagement, plugin.Store.Management))
        { accessSummaryGrants = plugin.Friends.Grants; accessSummaryManagement = plugin.Store.Management; accessItemSummaries.Clear(); }
        if (!accessItemSummaries.TryGetValue((friend, source), out var text))
        {
            text = string.Join(", ", items.Take(4).Select(i => (stock.FirstOrDefault(s => s.ItemId == i.ItemId && s.HighQuality == i.HighQuality)?.Name ?? $"Item {i.ItemId}") + (i.HighQuality ? " HQ" : "")))
                + (items.Length > 4 ? $" +{items.Length - 4} more" : "");
            accessItemSummaries[(friend, source)] = text;
        }
        return text;
    }
    private void BeginAccessEditor(StoreKey friend, StoreSource source, FriendGrant? grant, StoreStockItem[] stock)
    {
        accessFriend = friend; accessSource = source; accessOwner = plugin.Store.Owner; originalAccess = grant;
        accessLevel = grant == null ? 1 : grant.CanRequest ? 2 : 1; // No access / view / request.
        accessScope = grant != null && grant.Items == null ? 1 : 0;
        allowedItems.Clear(); if (grant?.Items is { } saved) foreach (var item in saved) allowedItems.Add(item);
        // Retain unpublished identities so editing another item cannot silently remove them.
        accessItems = stock.Concat(allowedItems.Where(a => !stock.Any(s => s.ItemId == a.ItemId && s.HighQuality == a.HighQuality))
            .Select(a => new StoreStockItem(a.ItemId, $"Item {a.ItemId} · not published", a.HighQuality, 0)))
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.HighQuality).ToArray();
        accessFilter = ""; matchingAccessItems = accessItems; accessItemPage = 0;
        accessReview = false; accessSaving = false; accessSavedMessage = ""; accessOpen = true;
    }
    private bool AccessChanged()
    {
        if (accessLevel == 0) return originalAccess != null;
        if (originalAccess == null || originalAccess.CanRequest != (accessLevel == 2)) return true;
        if (accessScope == 1) return originalAccess.Items != null;
        return originalAccess.Items == null || !allowedItems.SetEquals(originalAccess.Items);
    }
    private void SaveAccess()
    {
        if (accessFriend == null || accessSource == null || accessOwner != plugin.Store.Owner) return;
        var reader = accessFriend.Id; var source = accessSource.Id;
        var items = accessScope == 1 ? null : allowedItems.ToArray();
        var enabled = accessLevel != 0; var canRequest = accessLevel == 2;
        accessSaveVersion = plugin.Friends.GrantSaveResultVersion; accessSaving = true; accessSavedMessage = "";
        plugin.QueueAction(() => plugin.Friends.SetGrant(reader, source, enabled, items, canRequest));
    }
    private void DrawAccessEditor()
    {
        if (accessOpen) { ImGui.OpenPopup("Item access"); accessOpen = false; }
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowSize(new(Math.Min(TraderStyle.Px(680), display.X - TraderStyle.Px(32)), Math.Min(TraderStyle.Px(760), display.Y - TraderStyle.Px(48))), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal("Item access", ImGuiWindowFlags.NoResize)) return;
        if (accessFriend == null || accessSource == null || accessOwner != plugin.Store.Owner)
        { ImGui.CloseCurrentPopup(); ImGui.EndPopup(); return; }
        if (accessSaving && plugin.Friends.GrantSaveResultVersion != accessSaveVersion)
        {
            accessSaving = false;
            if (plugin.Friends.GrantSaveSucceeded)
            {
                notice = $"Access saved · {accessFriend.Label} · {accessSource.Label}";
                ImGui.CloseCurrentPopup(); ImGui.EndPopup(); return;
            }
            accessSavedMessage = plugin.Friends.Error; accessReview = false;
        }
        // Scroll only the editor body; Save/Cancel always remain visible at small window sizes.
        var footerHeight = ImGui.GetFrameHeightWithSpacing() + TraderStyle.Px(12);
        if (ImGui.BeginChild("AccessBody", new Vector2(0, -footerHeight)))
        {
            TraderStyle.Section(accessFriend.Label, $"Stock supplied by {accessSource.Label}");
            if (accessSavedMessage.Length > 0) UiTone.Wrapped(TraderStyle.Danger, accessSavedMessage);
            ImGui.BeginDisabled(accessSaving);
            if (accessReview)
            {
                ImGui.Spacing(); TraderStyle.Section("Review permission change");
                TraderStyle.Badge(accessLevel == 0 ? "No access" : accessLevel == 2 ? "Can request" : "View only", accessLevel == 0 ? TraderStyle.Gold : TraderStyle.Information);
                ImGui.TextWrapped(accessLevel == 0 ? "This friend's access to this supplier will be removed." : accessScope == 1
                    ? "Applies to all current and future items from this supplier." : $"Applies to {allowedItems.Count} selected item(s). Other items stay hidden.");
                UiTone.Wrapped(TraderStyle.Gold, accessLevel == 0
                    ? "Removing access stops active delivery communication immediately. End and reconcile active deliveries first."
                    : "Incompatible queued requests will be cancelled. Active deliveries must finish before this change can be saved.");
                if (accessLevel == 1) ImGui.TextWrapped("View-only access cancels this supplier's queued requests for this friend.");
                if (TraderStyle.SecondaryButton("Back to editing")) accessReview = false;
            }
            else
            {
                ImGui.Spacing(); TraderStyle.Section("Permission");
                var level = accessLevel;
                TraderStyle.Tabs("AccessLevel", ["No access", "View only", "Can request"], ref level);
                if (level != accessLevel) { accessLevel = level; accessSavedMessage = ""; }
                ImGui.TextWrapped(accessLevel == 0 ? "Hide this supplier's stock from this friend." : accessLevel == 1
                    ? "See item counts without requesting deliveries." : "See item counts, reserve stock and start automatic deliveries.");
                if (accessLevel != 0)
                {
                    ImGui.Spacing(); TraderStyle.Section("Items they can access");
                    ImGui.SetNextItemWidth(-1);
                    ImGui.Combo("##AccessScope", ref accessScope, "Only selected items\0All current and future items\0");
                    if (accessScope == 1)
                    {
                        TraderStyle.Badge($"{accessItems.Length} items now", TraderStyle.Information);
                        UiTone.Wrapped(TraderStyle.Gold, "New items published by this client will also be shared automatically.");
                    }
                    else DrawAccessItemPicker();
                }
            }
            ImGui.EndDisabled();
        }
        ImGui.EndChild(); ImGui.Separator();
        ImGui.BeginDisabled(accessSaving || plugin.Friends.Busy || plugin.Store.Busy || !AccessChanged()
            || accessLevel != 0 && accessScope == 0 && allowedItems.Count == 0);
        if (TraderStyle.PrimaryButton(accessSaving ? "Saving…" : accessReview ? "Apply changes" : "Save access"))
        {
            if (originalAccess != null && !accessReview) accessReview = true;
            else SaveAccess();
        }
        ImGui.EndDisabled(); TraderStyle.NextAction("Cancel");
        ImGui.BeginDisabled(accessSaving);
        if (TraderStyle.SecondaryButton("Cancel")) ImGui.CloseCurrentPopup();
        ImGui.EndDisabled(); ImGui.EndPopup();
    }
    private void DrawAccessItemPicker()
    {
        if (TraderStyle.SearchField("##AccessItemSearch", "Find an item…", ref accessFilter))
        {
            matchingAccessItems = accessItems.Where(i => i.Name.Contains(accessFilter.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray(); accessItemPage = 0;
        }
        if (TraderStyle.SmallAction("Select matching")) foreach (var i in matchingAccessItems) allowedItems.Add(new(i.ItemId, i.HighQuality));
        TraderStyle.NextAction("Clear matching"); if (TraderStyle.SmallAction("Clear matching")) foreach (var i in matchingAccessItems) allowedItems.Remove(new(i.ItemId, i.HighQuality));
        ImGui.TextColored(TraderStyle.Accent, $"{allowedItems.Count} selected · {matchingAccessItems.Length} matching items");
        if (accessItems.Length == 0)
        { TraderStyle.EmptyState("No published items", "Publish this client's items in My stock first, then return here."); return; }
        if (matchingAccessItems.Length == 0) { ImGui.TextDisabled("No matching items. Your selections are kept."); return; }
        // Pagination bounds draw and texture lookups without nesting a second scrolling list.
        const int pageSize = 12;
        TraderStyle.Pagination("AccessItems", matchingAccessItems.Length, pageSize, ref accessItemPage);
        if (ImGui.BeginTable("AccessItemsTable", 2, TraderStyle.DataTable))
        {
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Published", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(90));
            ImGui.TableHeadersRow();
            for (var index = accessItemPage * pageSize; index < Math.Min(matchingAccessItems.Length, (accessItemPage + 1) * pageSize); index++)
            {
                var item = matchingAccessItems[index]; var identity = new FriendAllowedItem(item.ItemId, item.HighQuality);
                var selected = allowedItems.Contains(identity);
                ImGui.PushID($"{item.ItemId}-{item.HighQuality}"); ImGui.TableNextRow(); ImGui.TableNextColumn();
                if (ImGui.Checkbox("##Allowed", ref selected)) { if (selected) allowedItems.Add(identity); else allowedItems.Remove(identity); }
                ImGui.SameLine(); ItemIcons.Draw(item.ItemId, item.HighQuality);
                ImGui.TextWrapped(item.Name + (item.HighQuality ? " HQ" : ""));
                TraderStyle.Tooltip(item.Name + (item.HighQuality ? " HQ" : ""));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(item.Quantity.ToString("N0")); ImGui.PopID();
            }
            ImGui.EndTable();
        }
        ImGui.TextDisabled("New items stay hidden until selected here.");
    }
}
