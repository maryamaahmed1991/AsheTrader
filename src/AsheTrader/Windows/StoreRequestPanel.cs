using System.Numerics;
using AsheTrader.Core.Store;
using AsheTrader.Core.Ui;
using AsheTrader.Store;
using AsheTrader.Workflow;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private string requestFilter = "";
    private FriendOffer? requestOffer;
    private string requestQuery = "";
    private bool requestLargest;
    private bool requestEnableAutoRetainer;
    private bool cachedRequestLargest;
    private StoreStockItem[] requestRows = [];
    private int requestPage;
    private int orderPage;
    private FriendOrder[]? orderSource;
    private FriendOrder[] orderRows = [];
    private readonly Dictionary<string, TradeReceipt?> receiptCache = [];
    private void DrawRequestItems()
    {
        var service = plugin.Friends;
        if (service.SelectedAccess != shopAccess) return;
        if (service.Offers.Length == 0)
        {
            if (service.Busy) { TraderStyle.Loading("Loading shared stock…"); return; }
            TraderStyle.EmptyState(service.OffersUpdatedAt == null ? "Stock has not loaded yet" : "No shared stock yet",
                shopAccess?.Role == "reader" ? "The owner needs to publish My stock and choose which items your invitation may see." : "Publish providers and items in My stock to see them here.");
            return;
        }
        if (service.Offers.Length == 1 && string.IsNullOrEmpty(friendSource)) friendSource = service.Offers[0].SourceId;
        ImGui.BeginDisabled(service.Active != null || service.HasPendingRequest || service.Busy);
        if (service.Offers.Length > 1 || !service.Offers.Any(o => o.SourceId == friendSource))
        {
            TraderStyle.FieldLabel("Supplying client");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##RequestSupplier", service.Offers.FirstOrDefault(o => o.SourceId == friendSource)?.Label ?? "Choose a supplying client"))
            {
                foreach (var offer in service.Offers) if (ImGui.Selectable(offer.Label + "##" + offer.SourceId, offer.SourceId == friendSource))
                { friendSource = offer.SourceId; friendCart.Clear(); confirmFriendRequest = false; }
                ImGui.EndCombo();
            }
        }
        var selected = service.Offers.FirstOrDefault(o => o.SourceId == friendSource);
        if (selected == null) { ImGui.TextDisabled("Choose a supplying client to see its shared stock."); ImGui.EndDisabled(); return; }
        var canRequest = shopAccess?.Role == "reader" && selected.CanRequest;
        if (!canRequest) { confirmFriendRequest = false; friendCart.Clear(); }
        TraderStyle.Section(selected.Label);
        if (canRequest) DrawSupplierReadiness(selected);
        else
        {
            TraderStyle.Badge(shopAccess?.Role == "reader" ? "View only" : "Store preview", TraderStyle.Muted);
            TraderStyle.Tooltip(shopAccess?.Role == "reader" ? "You can see these items. Ask the owner for request access." : "This is your published stock. Friends see only the items allowed by their invitations.");
        }
        ImGui.TextDisabled($"Stock published {selected.UpdatedAt.ToLocalTime():g}");
        if (DateTimeOffset.UtcNow - selected.UpdatedAt > TimeSpan.FromHours(24))
            UiTone.Wrapped(UiTone.Warning, "Stock was published over a day ago. Delivered quantities may be lower.");
        if (canRequest) TraderStyle.Journey("Checkout", ["Choose items", "Review delivery", "Track order"], confirmFriendRequest ? 1 : 0);
        if (!confirmFriendRequest)
        {
            TraderStyle.SearchField("##RequestFilter", "Find items · comma-separated names accepted", ref requestFilter);
            TraderStyle.Toggle("Largest stock first", ref requestLargest);
            if (!ReferenceEquals(requestOffer, selected) || requestQuery != requestFilter || cachedRequestLargest != requestLargest)
            {
                if (requestOffer?.SourceId != selected.SourceId || requestQuery != requestFilter || cachedRequestLargest != requestLargest) requestPage = 0;
                requestOffer = selected; requestQuery = requestFilter; cachedRequestLargest = requestLargest;
                var matches = selected.Items.Where(i => StorePresentation.MatchesItems(i.Name, requestFilter));
                requestRows = (requestLargest ? matches.OrderByDescending(i => i.Quantity).ThenBy(i => i.Name) : matches.OrderBy(i => i.Name).ThenBy(i => i.HighQuality)).ToArray();
            }
            TraderStyle.Pagination("RequestPages", requestRows.Length, 50, ref requestPage);
            if (requestRows.Length == 0) TraderStyle.EmptyState("No matching items", "Try a different search or refresh available stock.");
            var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(680);
            if (ImGui.BeginTable("RequestStock", (wide ? 3 : 2) + (canRequest ? 1 : 0), TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, TraderStyle.ListHeight(canRequest ? 220 : 48, 160, 460))))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2);
                ImGui.TableSetupColumn("Available", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(100));
                if (wide) ImGui.TableSetupColumn("Gil / unit", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(100));
                if (canRequest) ImGui.TableSetupColumn("Your quantity", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(125)); ImGui.TableHeadersRow();
                foreach (var item in requestRows.Skip(requestPage * 50).Take(50))
                {
                    var key = (item.ItemId, item.HighQuality); var amount = friendCart.GetValueOrDefault(key);
                    ImGui.TableNextRow(); ImGui.TableNextColumn(); ItemIcons.Draw(item.ItemId, item.HighQuality); ImGui.TextWrapped(item.Name + (item.HighQuality ? " HQ" : ""));
                    var price = selected.Prices?.FirstOrDefault(p => p.ItemId == item.ItemId && p.HighQuality == item.HighQuality);
                    if (!wide) ImGui.TextDisabled(price == null ? "Price not set" : $"{price.UnitPrice:N0} gil / unit");
                    ImGui.TableNextColumn(); DrawStockCount(selected, item);
                    if (wide) { ImGui.TableNextColumn(); ImGui.TextUnformatted(price == null ? "Not set" : $"{price.UnitPrice:N0}"); }
                    if (!canRequest) continue;
                    ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1); ImGui.BeginDisabled(item.Quantity == 0 && amount == 0);
                    if (ImGui.InputInt($"##request{item.ItemId}{item.HighQuality}", ref amount)) friendCart[key] = Math.Clamp(amount, 0, (int)Math.Min(item.Quantity, 1_000_000_000));
                    ImGui.EndDisabled();
                }
                ImGui.EndTable();
            }
        }
        if (!canRequest) { ImGui.EndDisabled(); return; }
        var lines = selected.Items.Where(i => friendCart.GetValueOrDefault((i.ItemId, i.HighQuality)) > 0)
            .Select(i => i with { Quantity = (ulong)friendCart[(i.ItemId, i.HighQuality)] }).ToArray();
        var stockChanged = friendCart.Any(c => c.Value > 0 && !selected.Items.Any(i => i.ItemId == c.Key.Item1 && i.HighQuality == c.Key.Item2 && (ulong)c.Value <= i.Quantity));
        if (stockChanged)
        {
            UiTone.Wrapped(UiTone.Warning, "Stock changed. Adjust your quantities before continuing.");
            if (TraderStyle.ActionButton("Use available quantities"))
            {
                foreach (var key in friendCart.Keys.ToArray()) friendCart[key] = (int)Math.Min((ulong)Math.Max(0, friendCart[key]), selected.Items.FirstOrDefault(i => i.ItemId == key.Item1 && i.HighQuality == key.Item2)?.Quantity ?? 0);
                confirmFriendRequest = false;
            }
        }
        if (!confirmFriendRequest)
        {
            ImGui.Spacing();
            var quote = InvoicePricing.Quote(lines, selected.Prices ?? []);
            TraderStyle.Section("Your basket", $"{lines.Length} item types · {lines.Sum(i => (long)i.Quantity):N0} items");
            ImGui.TextColored(TraderStyle.Accent, quote is {} total ? $"{total:N0} gil estimated" : "Some prices are not set");
            ImGui.BeginDisabled(lines.Length == 0 || stockChanged || service.OffersError.Length > 0);
            if (TraderStyle.PrimaryButton("Choose recipient & review")) confirmFriendRequest = true;
            ImGui.EndDisabled(); TraderStyle.NextAction("Clear quantities");
            if (TraderStyle.ActionButton("Clear quantities")) friendCart.Clear();
        }
        else
        {
            if (TraderStyle.BeginCard("RequestReview"))
            {
                TraderStyle.Section("Review your delivery");
                var quote = InvoicePricing.Quote(lines, selected.Prices ?? []);
                ImGui.TextWrapped(quote is { } total ? $"Quoted total: {total:N0} gil. Only delivered quantities will be invoiced." : "Quote unavailable: some prices are unset or the total exceeds the supported limit. Confirm pricing with the supplier before requesting.");
                if (ImGui.BeginTable("BasketReview", 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY,
                    new(0, Math.Min(TraderStyle.Px(200), ImGui.GetFrameHeightWithSpacing() * (lines.Length + 1)))))
                {
                    ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Quantity", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(125));
                    ImGui.TableHeadersRow();
                    foreach (var item in lines)
                    {
                        ImGui.TableNextRow(); ImGui.TableNextColumn(); ItemIcons.Draw(item.ItemId, item.HighQuality);
                        ImGui.TextWrapped(item.Name + (item.HighQuality ? " · HQ" : ""));
                        ImGui.TableNextColumn(); ImGui.TextUnformatted($"{item.Quantity:N0}");
                    }
                    ImGui.EndTable();
                }
                ImGui.Spacing();
                var recipient = plugin.Config.Characters.FirstOrDefault(c => c.ContentId == friendRecipient);
                TraderStyle.FieldLabel("Deliver to");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##DeliverTo", recipient == null ? "Choose your receiving character" : $"{recipient.Name}@{recipient.World}"))
                {
                    foreach (var character in plugin.Config.Characters.OrderBy(c => c.World).ThenBy(c => c.Name))
                        if (ImGui.Selectable($"{character.Name}@{character.World}##{character.ContentId}", friendRecipient == character.ContentId)) friendRecipient = character.ContentId;
                    ImGui.EndCombo();
                }
                if (TraderStyle.SmallAction("Refresh characters from AutoRetainer")) plugin.QueueAction(plugin.Workflow.RefreshLocalRoster);
                ImGui.TextWrapped("Both games must stay running. This will log in your recipient, travel, receive and deposit these items. AR Multi pauses for delivery.");
                TraderStyle.Toggle("Enable AutoRetainer Multi Mode when finished", ref requestEnableAutoRetainer);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Optional. Unchecked leaves this PC's AR Multi Mode off after delivery. The supplier controls their own PC. This choice is saved with your request and survives reconnects.");
                ImGui.BeginDisabled(recipient == null || lines.Length == 0 || stockChanged || service.OffersError.Length > 0 || !plugin.Workflow.CanStartFriendDelivery);
                if (TraderStyle.PrimaryButton(StorePresentation.Readiness(selected.Delivery, DateTimeOffset.UtcNow) == "ready" ? "Request delivery" : "Reserve & join queue"))
                { var recipientId = friendRecipient; var offer = selected; var enableAr = requestEnableAutoRetainer; confirmFriendRequest = false; plugin.QueueAction(() => service.Request(offer, recipientId, lines, enableAr)); storePage = StorePage.Activity; plugin.Config.Ui.StorePage = (int)storePage; plugin.Save(); incomingHistory = false; }
                ImGui.EndDisabled(); TraderStyle.NextAction("Back to items");
                if (TraderStyle.ActionButton("Back to items")) confirmFriendRequest = false;
                if (!plugin.Workflow.CanStartFriendDelivery) ImGui.TextWrapped("Finish this PC's current job before requesting a delivery.");
            }
            TraderStyle.EndCard();
        }
        ImGui.EndDisabled();
    }

    private void DrawDeliveryBanner()
    {
        var service = plugin.Friends;
        if (service.Active is not { } active)
        {
            if (service.HasPendingRequest)
            {
                UiTone.Wrapped(service.NeedsReconnect?UiTone.Warning:UiTone.Info,
                    service.NeedsReconnect?"Request submission paused. "+service.RecoveryAttention:"Retrying the saved request automatically. Its original request ID prevents duplicate reservations.");
                if(service.NeedsReconnect)
                {
                    ImGui.BeginDisabled(service.Busy);
                    if(TraderStyle.ActionButton("Continue request"))plugin.QueueAction(service.Reconnect);
                    TraderStyle.NextAction("Check submission");if(TraderStyle.ActionButton("Check submission"))plugin.QueueAction(service.ClearUnsubmittedRequest);
                    ImGui.EndDisabled();
                }
                else if(TraderStyle.ActionButton("Pause request"))plugin.QueueAction(service.Pause);
            }
            return;
        }
        if (TraderStyle.BeginCard("CurrentStoreDelivery"))
        {
            var presentation = FriendDeliveryStatus.Read(service, plugin.Workflow);
            TraderStyle.Badge(presentation.Label, presentation.State is ActivityState.Attention or ActivityState.Paused ? TraderStyle.Gold
                : presentation.State == ActivityState.Waiting ? TraderStyle.Muted : TraderStyle.Accent);
            ImGui.TextWrapped($"{(service.Supplying ? "Supplying" : "Receiving")} · {active.Recipient.Name}@{active.Recipient.World}");
            ImGui.TextWrapped(presentation.Detail);
            ImGui.BeginDisabled(service.Busy);
            if (presentation.Finalizing)
            {
                if (service.NeedsReconnect && presentation.State == ActivityState.Attention && TraderStyle.ActionButton("Retry finalization")) plugin.QueueAction(service.Reconnect);
            }
            else
            {
                if (service.NeedsReconnect && TraderStyle.ActionButton(service.PausedByUser?"Continue delivery":"Retry after resolving issue")) plugin.QueueAction(service.Reconnect);
                if (!service.NeedsReconnect && TraderStyle.ActionButton("Pause delivery")) plugin.QueueAction(()=>{plugin.Workflow.Pause("Paused by user.");service.Pause();});
            }
            if (active.State == "queued" && TraderStyle.ConfirmButton("CancelActiveRequest", "Cancel queued request", "Cancel this request?", "Reserved stock will become available again. Completed deliveries are retained.", "Cancel request")) plugin.QueueAction(() => service.Cancel(active));
            if (!presentation.Finalizing && active.State == "active" && service.Supplying && plugin.Workflow.FriendDeliveryConnected)
            {
                if (TraderStyle.ConfirmButton("EndDelivery", "End delivery", "End this delivery?", "Stop remaining transfers and record confirmed deliveries. Both clients confirm their actions have stopped before unused stock is released. No inventory reconciliation is required.", "End delivery")) plugin.QueueAction(() => { plugin.Workflow.Pause("Ending friend delivery."); plugin.Workflow.EndPausedJob(); });
            }
            ImGui.EndDisabled();
        }
        TraderStyle.EndCard();
    }
}
