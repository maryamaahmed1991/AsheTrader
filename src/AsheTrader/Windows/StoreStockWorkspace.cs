using AsheTrader.Core.Store;
using AsheTrader.Workflow;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using System.Globalization;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private int stockView, stockFilter;
    private string supplyTableSearch = "";
    private bool stockAddItems, stockReview;
    private bool stockWorkspaceInitialized;
    private (uint Id, bool Hq)? selectedSupplyItem;
    private long nextSupplyOverview;
    private DateTimeOffset? stockPublishedAt;
    private FriendSupplyProfile? stockPublishedProfile;
    private Dictionary<uint, string>? supplyNames;
    private readonly Dictionary<(uint Id, bool Hq), string> supplyHoldInputs = [];
    private static readonly string[] StockViews = ["Items & prices", "Providers", "Settings"];

    private void DrawStockWorkspace()
    {
        var service = plugin.Friends;
        if (!stockWorkspaceInitialized)
        {
            stockView = plugin.Config.Ui.StockView; stockFilter = plugin.Config.Ui.StockFilter;
            supplyTableSearch = plugin.Config.Ui.StockSearch; stockWorkspaceInitialized = true;
        }
        if (stockPublishedProfile == null || stockPublishedAt != service.PublishedAt)
        { stockPublishedAt = service.PublishedAt; stockPublishedProfile = service.PublishedSupply; }
        if (service.HasPublishedSupply && Environment.TickCount64 >= nextSupplyOverview && !service.ReadingSupplyOverview)
        {
            nextSupplyOverview = Environment.TickCount64 + 30_000;
            plugin.QueueAction(service.RefreshSupplyOverview);
        }
        var locked = service.Busy || service.Active != null;
        TraderStyle.Section(service.HasPublishedSupply ? service.ProfileName : "My stock");
        TraderStyle.NextAction("Unpublished changes");
        TraderStyle.Badge(!service.HasPublishedSupply ? "Not published" : service.SupplyHasChanges ? "Unpublished changes" : "Published", !service.HasPublishedSupply || service.SupplyHasChanges ? TraderStyle.Gold : TraderStyle.Success);
        TraderStyle.NextAction("Help"); StoreHelp("StockWorkspaceHelp", "Your stock workspace", "Available counts are hosted snapshots for this supplying client, after personal holds and outstanding requests. They are not live inventory checks. Edit items, holds and providers, then publish changes. Refresh counts reads Allagan Tools for the last published selection without applying your draft. Friends still need delivery access in People & PCs.");
        if (stockView != 1)
        {
        ImGui.BeginDisabled(locked || !service.HasPublishedSupply);
        var enabled = service.Enabled;
        if (TraderStyle.Toggle("Automatic deliveries", ref enabled)) { var value = enabled; plugin.QueueAction(() => service.SetEnabled(value)); }
        ImGui.EndDisabled();
        TraderStyle.NextAction("Publish first"); TraderStyle.Badge(!service.HasPublishedSupply ? "Publish first" : !service.Enabled ? "Paused" : service.Active != null || !plugin.Workflow.CanStartFriendDelivery ? "Busy" : "Ready", !service.HasPublishedSupply || !service.Enabled ? TraderStyle.Muted : TraderStyle.Success);
        if (service.HasPublishedSupply && !service.Enabled) ImGui.TextWrapped("Stock stays visible. Enable deliveries when ready.");

        ImGui.BeginDisabled(locked || !service.HasPublishedSupply || !plugin.Workflow.CanStartFriendDelivery);
        if (TraderStyle.SecondaryButton("Refresh counts")) plugin.QueueAction(service.RefreshStockCounts);
        TraderStyle.Tooltip("Read Allagan Tools and refresh the last published items and providers. Draft edits are not published. Outstanding requests may defer this refresh.");
        ImGui.EndDisabled();
        TraderStyle.NextAction("Review & publish changes");
        }
        else TraderStyle.NextAction("Review & publish changes");
        ImGui.BeginDisabled(locked || HasInvalidSupplyHolds() || (service.HasPublishedSupply && !service.SupplyHasChanges && service.SupplyOverview?.Enabled != false));
        if (TraderStyle.PrimaryButton("Review & publish changes")) stockReview = !stockReview;
        ImGui.EndDisabled();
        if (stockView != 1 && service.PublishedAt is { } published) ImGui.TextDisabled($"Inventory published {published.ToLocalTime():g}");
        if (service.Busy) ImGui.TextWrapped(service.Status);
        else if (stockView != 1 && service.StockRefreshStatus.Length > 0) ImGui.TextWrapped(service.StockRefreshStatus);
        if (service.SupplyOverviewError.Length > 0) UiTone.Wrapped(UiTone.Warning, service.SupplyOverviewError);
        else if (service.ReadingSupplyOverview) ImGui.TextDisabled("Updating hosted availability…");
        if (service.SupplyOverview is { Enabled: false }) UiTone.Wrapped(UiTone.Warning, "This client's hosted offer is not enabled. Review and publish your supply selection.");
        if (HasInvalidSupplyHolds()) UiTone.Wrapped(UiTone.Warning, "Correct invalid Hold amounts before publishing. Enter a whole number of 0 or more; previous valid amounts are kept.");

        if (stockReview) DrawStockPublishReview(locked);
        ImGui.Spacing();
        if (TraderStyle.Tabs("StockViews", StockViews, ref stockView)) { plugin.Config.Ui.StockView = stockView; plugin.Save(); }
        ImGui.BeginDisabled(locked);
        if (stockView == 0) DrawSupplyTable();
        else if (stockView == 1) DrawSupplyProviders();
        else DrawSupplySettings();
        ImGui.EndDisabled();
    }

    private void DrawSupplyTable()
    {
        var service = plugin.Friends; var profile = service.Supply; var billing = plugin.Billing;
        billing.EnsureLoaded();
        catalog ??= Plugin.DataManager.GetExcelSheet<Item>().Where(x => x.RowId > 1 && !x.Name.IsEmpty && !x.IsUntradable)
            .Select(x => (x.RowId, x.Name.ToString())).OrderBy(x => x.Item2).ToList();
        supplyNames ??= catalog.ToDictionary(i => i.Id, i => i.Name);
        if (TraderStyle.SearchField("##SupplyTableSearch", "Find stocked items · comma-separated names", ref supplyTableSearch))
        { plugin.Config.Ui.StockSearch = supplyTableSearch; plugin.Save(); }
        if (TraderStyle.SecondaryButton(stockAddItems ? "Close item picker" : "Add items")) stockAddItems = !stockAddItems;
        TraderStyle.NextAction(180); ImGui.SetNextItemWidth(TraderStyle.Px(180));
        if (ImGui.Combo("##StockFilter", ref stockFilter, "All items\0Unpriced\0Unavailable\0"))
        { plugin.Config.Ui.StockFilter = stockFilter; plugin.Save(); }
        if (stockAddItems)
        {
            ImGui.PushID("StockAdd");
            if (DrawSupplyItemPicker()) plugin.QueueAction(service.SaveSupplyDraft);
            ImGui.PopID(); ImGui.Separator();
        }
        var snapshot = service.SupplyOverview;
        ImGui.TextWrapped($"{profile.Items.Count}/50 item selections · NQ and HQ are separate");
        TraderStyle.NextAction("Help"); StoreHelp("SupplyHolds", "Personal stock holds", "Hold is the total quantity to keep across this item's selected providers on this supplying client. It is not a per-character amount. Only surplus stock is published, then outstanding requests are subtracted. NQ and HQ have separate holds; 0 keeps none. Use Review & publish changes to apply hold edits.");
        if (service.HasPublishedSupply && service.SupplyHasChanges) ImGui.TextWrapped("Counts reflect published stock. Draft edits are not live.");
        if (profile.Items.Count == 0)
        {
            TraderStyle.EmptyState("Choose items to supply", service.HasPublishedSupply
                ? "Use Add items. Your published selection stays available until you publish a replacement."
                : "Choose characters in Providers, use Add items here, and set a meeting point in Settings. Publish when ready.");
            return;
        }
        var visibleItems = 0;
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(900);
        var tableHeight = TraderStyle.ListHeight(selectedSupplyItem.HasValue ? 300 : 150, 160, 560);
        if (ImGui.BeginTable("SupplyStock", wide ? 6 : 4, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, tableHeight)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2);
            ImGui.TableSetupColumn("Available", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(100));
            if (wide) ImGui.TableSetupColumn("Reserved", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(100));
            ImGui.TableSetupColumn("Hold", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(120));
            ImGui.TableSetupColumn("Gil / unit", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(135));
            if (wide) ImGui.TableSetupColumn("Providers", ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableHeadersRow();
            foreach (var item in profile.Items)
            {
                var key = (item.ItemId, item.HighQuality);
                var name = supplyNames.GetValueOrDefault(item.ItemId) ?? $"Item {item.ItemId}";
                var row = snapshot?.Rows.GetValueOrDefault(key);
                var publishedItem = stockPublishedProfile?.Items.FirstOrDefault(i => i.ItemId == item.ItemId && i.HighQuality == item.HighQuality);
                var wasPublished = publishedItem != null;
                // A missing server row means zero only for a confirmed published selection; a draft addition is unknown.
                var known = snapshot != null && wasPublished;
                var available = row?.Available ?? 0;
                var priced = billing.PriceDraft.TryGetValue(key, out var value);
                if (!StorePresentation.MatchesItems(name, supplyTableSearch) || stockFilter == 1 && priced || stockFilter == 2 && (!known || available > 0)) continue;
                visibleItems++;
                ImGui.PushID($"stock{item.ItemId}-{item.HighQuality}");
                ImGui.TableNextRow(); ImGui.TableNextColumn(); ItemIcons.Draw(item.ItemId, item.HighQuality);
                if (DrawSupplyItemName(name + (item.HighQuality ? " HQ" : ""), selectedSupplyItem == key)) selectedSupplyItem = key;
                TraderStyle.Tooltip(name + (item.HighQuality ? " · HQ" : "") + "\nSelect to edit providers or remove this item from the draft.");
                if (!wasPublished) ImGui.TextColored(TraderStyle.Gold, "New · not published");
                if (!wide) ImGui.TextDisabled($"{(item.Providers ?? profile.Providers).Count} providers");
                ImGui.TableNextColumn();
                ImGui.TextColored(known ? TraderStyle.Accent : TraderStyle.Muted, known ? $"{available:N0}" : "—");
                TraderStyle.Tooltip(known ? $"Published surplus: {row?.Published ?? 0:N0}\nPersonal hold already excluded: {publishedItem?.HoldQuantity ?? 0:N0}\nReserved for requests: {row?.Reserved ?? 0:N0}\nFetched: {snapshot!.RetrievedAt.ToLocalTime():g}\nDraft edits do not change these published counts." : "Publish this selection and load its hosted counts first.");
                if (!wide && known && row?.Reserved > 0) ImGui.TextDisabled($"{row.Reserved:N0} reserved");
                if (wide) { ImGui.TableNextColumn(); ImGui.TextUnformatted(known ? $"{row?.Reserved ?? 0:N0}" : "—"); }
                ImGui.TableNextColumn();
                DrawSupplyHold(item, publishedItem);
                ImGui.TableNextColumn();
                ImGui.BeginDisabled(billing.Busy || !billing.Current || !billing.CanEditPrices);
                if (ImGui.Checkbox("##Priced", ref priced)) billing.SetPrice(item.ItemId, item.HighQuality, priced ? value : null);
                TraderStyle.Tooltip("Set a unit price. Unchecked means unpriced, not free.");
                ImGui.SameLine(); ImGui.BeginDisabled(!priced); ImGui.SetNextItemWidth(-1);
                if (ImGui.InputInt("##UnitPrice", ref value, 0, 0)) billing.SetPrice(item.ItemId, item.HighQuality, value);
                ImGui.EndDisabled(); ImGui.EndDisabled();
                if (!billing.Current) ImGui.TextDisabled("Loading…");
                else if (!priced) ImGui.TextDisabled("Unpriced");
                else if (value == 0) ImGui.TextDisabled("Free");
                if (wide)
                {
                    ImGui.TableNextColumn();
                    if (TraderStyle.SmallAction($"{(item.Providers ?? profile.Providers).Count} · Edit")) selectedSupplyItem = key;
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (visibleItems == 0) ImGui.TextDisabled("No items match these filters.");
        ImGui.BeginDisabled(billing.Busy || !billing.Current || !billing.CanEditPrices || !billing.PricesDirty);
        if (TraderStyle.PrimaryButton("Save prices")) billing.SavePrices();
        TraderStyle.NextAction("Discard price edits");
        if (TraderStyle.ConfirmButton("StockDiscardPrices", "Discard price edits", "Discard unsaved prices?", "Reload saved prices. Item and provider edits will be kept.", "Discard")) billing.DiscardPrices();
        ImGui.EndDisabled();
        TraderStyle.NextAction("Help"); StoreHelp("SupplyPrices", "Saved prices", "Unit prices are shared across your store. Save prices updates new quotes; existing request quotes and invoices keep their recorded prices. An unchecked price is unpriced, not free. Enter 0 explicitly for a free item.");
        if (billing.PricesDirty) UiTone.Wrapped(TraderStyle.Gold, "Unsaved prices · save separately from stock changes");
        if (!billing.CanEditPrices) ImGui.TextWrapped("Prices are editable on a client connected as the store owner.");
        if (billing.Status.Length > 0) ImGui.TextWrapped(billing.Status);
        if (selectedSupplyItem is { } selected && profile.Items.FirstOrDefault(i => (i.ItemId, i.HighQuality) == selected) is { } detail)
        {
            ImGui.Spacing(); ImGui.Separator();
            TraderStyle.Section(supplyNames.GetValueOrDefault(detail.ItemId) ?? $"Item {detail.ItemId}", detail.HighQuality ? "High quality · provider selection" : "Normal quality · provider selection");
            ImGui.PushID($"StockDetails{detail.ItemId}-{detail.HighQuality}");
            if (DrawSupplyItemProviders(detail, true)) plugin.QueueAction(service.SaveSupplyDraft);
            if (TraderStyle.ConfirmButton("RemoveSupplyItem", "Remove from supply…", "Remove this item from the draft?", "Friends continue to see the published item until you publish changes. Prices and existing invoices are retained.", "Remove item"))
            { profile.Items.Remove(detail); supplyHoldInputs.Remove(selected); selectedSupplyItem = null; plugin.QueueAction(service.SaveSupplyDraft); }
            TraderStyle.NextAction("Close details"); if (TraderStyle.SecondaryButton("Close details")) selectedSupplyItem = null;
            ImGui.PopID();
        }
    }

    private static bool TryReadSupplyHold(string input, out ulong amount)
    {
        amount = 0;
        return input.Length == 0 || ulong.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out amount);
    }

    private static bool DrawSupplyItemName(string label, bool selected)
    {
        var position = ImGui.GetCursorScreenPos();
        var width = Math.Max(1, ImGui.GetContentRegionAvail().X);
        var height = Math.Max(ImGui.GetTextLineHeight(), ImGui.CalcTextSize(label, false, width).Y);
        var clicked = ImGui.Selectable("##SupplyItem", selected, ImGuiSelectableFlags.None, new(width, height));
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(), position, ImGui.GetColorU32(TraderStyle.Text), label, width);
        return clicked;
    }

    private bool HasInvalidSupplyHolds() => plugin.Friends.Supply.Items.Any(item =>
        supplyHoldInputs.TryGetValue((item.ItemId, item.HighQuality), out var input) && !TryReadSupplyHold(input, out _));

    private void DrawSupplyHold(FriendSupplyItem item, FriendSupplyItem? published)
    {
        var key = (item.ItemId, item.HighQuality);
        if (!supplyHoldInputs.TryGetValue(key, out var input)) input = item.HoldQuantity.ToString(CultureInfo.InvariantCulture);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##Hold", "0", ref input, 24, ImGuiInputTextFlags.CharsDecimal))
        {
            supplyHoldInputs[key] = input;
            if (TryReadSupplyHold(input, out var amount) && item.HoldQuantity != amount)
            { item.HoldQuantity = amount; plugin.QueueAction(plugin.Friends.SaveSupplyDraft); }
        }
        TraderStyle.Tooltip($"Keep this many for personal use across this item's providers on this client.\n0 = no personal hold. Apply with Review & publish changes.\nDraft hold: {item.HoldQuantity:N0}\nPublished hold: {published?.HoldQuantity ?? 0:N0}");
        if (!TryReadSupplyHold(input, out _))
        {
            ImGui.TextColored(TraderStyle.Danger, "Invalid amount");
            TraderStyle.Tooltip($"Enter a whole number from 0 to {ulong.MaxValue:N0}. The last valid amount is still saved.");
        }
    }

    private void DrawStockPublishReview(bool locked)
    {
        var service = plugin.Friends;
        TraderStyle.Section("Review stock changes");
        var before = stockPublishedProfile?.Items ?? [];
        var after = service.Supply.Items;
        var added = after.Count(i => !before.Any(b => b.ItemId == i.ItemId && b.HighQuality == i.HighQuality));
        var removed = before.Count(i => !after.Any(b => b.ItemId == i.ItemId && b.HighQuality == i.HighQuality));
        var providerChanges = after.Count(i => before.FirstOrDefault(b => b.ItemId == i.ItemId && b.HighQuality == i.HighQuality) is { } old
            && !(i.Providers ?? service.Supply.Providers).ToHashSet().SetEquals(old.Providers ?? stockPublishedProfile!.Providers));
        ImGui.TextWrapped($"{added} items added · {removed} removed · {service.Supply.Providers.Count} selected providers");
        if (providerChanges > 0) ImGui.TextWrapped($"Provider assignments changed for {providerChanges} item(s).");
        foreach (var item in after)
        {
            var previousHold = before.FirstOrDefault(b => b.ItemId == item.ItemId && b.HighQuality == item.HighQuality)?.HoldQuantity ?? 0;
            if (previousHold != item.HoldQuantity)
                ImGui.TextWrapped($"Hold · {SupplyItemName(item)}: {previousHold:N0} to {item.HoldQuantity:N0}");
        }
        if (stockPublishedProfile?.Name != service.Supply.Name) ImGui.TextWrapped($"Supply name: {service.Supply.Name}");
        var meeting = service.Supply.Meeting;
        var place = Plugin.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(meeting.TerritoryId)?.PlaceName.Value.Name.ToString();
        ImGui.TextWrapped($"Meeting: {place ?? meeting.TerritoryId.ToString()} · ({meeting.X:F1}, {meeting.Y:F1}, {meeting.Z:F1})");
        foreach (var item in before.Where(b => !after.Any(i => b.ItemId == i.ItemId && b.HighQuality == i.HighQuality)))
            ImGui.TextWrapped($"Removing: {supplyNames?.GetValueOrDefault(item.ItemId) ?? $"Item {item.ItemId}"}{(item.HighQuality ? " HQ" : "")}");
        ImGui.TextWrapped("Applies the current items, personal holds, providers and meeting point. Automatic deliveries pause after publishing; enable them when ready. Prices are saved separately.");
        string? invalid = null;
        try { _ = service.Supply.ToTemplate(plugin.Config.Characters.Select(c => c.ContentId)); }
        catch (InvalidOperationException ex) { invalid = ex.Message; }
        if (invalid != null) UiTone.Wrapped(UiTone.Warning, invalid);
        ImGui.BeginDisabled(locked || HasInvalidSupplyHolds() || invalid != null || (service.HasPublishedSupply && !service.SupplyHasChanges && service.SupplyOverview?.Enabled != false));
        if (TraderStyle.PrimaryButton("Publish changes")) { plugin.QueueAction(service.PublishSupply); stockReview = false; nextSupplyOverview = 0; }
        ImGui.EndDisabled(); TraderStyle.NextAction("Keep editing");
        if (TraderStyle.SecondaryButton("Keep editing")) stockReview = false;
        ImGui.Separator();
    }

    private void DrawSupplySettings()
    {
        var service = plugin.Friends;
        var name = service.Supply.Name;
        TraderStyle.Section("Store identity");
        TraderStyle.FieldLabel("Supply name");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##SupplyName", "Supply name shown to friends", ref name, 81))
        { service.Supply.Name = name; plugin.QueueAction(service.SaveSupplyDraft); }
        TraderStyle.Tooltip("Name shown to friends after publishing.");
        if (DrawSupplyMeeting()) plugin.QueueAction(service.SaveSupplyDraft);
        TraderStyle.Section("Stock refresh");
        var auto = service.AutoRefreshStock;
        if (TraderStyle.Toggle("Refresh published counts automatically", ref auto))
        { var value = auto; plugin.QueueAction(() => service.SetStockRefresh(value, service.StockRefreshMinutes)); }
        TraderStyle.FieldLabel("Refresh interval");
        ImGui.SetNextItemWidth(TraderStyle.Px(180));
        if (ImGui.BeginCombo("##StockRefreshInterval", $"{service.StockRefreshMinutes} minutes"))
        {
            foreach (var minutes in new[] { 5, 10 })
                if (ImGui.Selectable($"{minutes} minutes", minutes == service.StockRefreshMinutes))
                { var value = minutes; plugin.QueueAction(() => service.SetStockRefresh(service.AutoRefreshStock, value)); }
            ImGui.EndCombo();
        }
        TraderStyle.HelpText("What refreshes?", "Refresh uses the last published selection. Unpublished edits stay private until you publish them.");
        if (plugin.Store.Owner != null && TraderStyle.SecondaryButton("Manage friend access")) OpenStorePeople(0);
    }
}
