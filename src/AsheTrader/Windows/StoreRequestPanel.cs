using System.Numerics;
using AsheTrader.Core.Store;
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
        if (service.SelectedAccess?.Url != shopAccess?.Url) return;
        if (service.Offers.Length == 0)
        {
            TraderStyle.Section("No delivery stock available");
            ImGui.TextWrapped("The owner needs to publish items for delivery and allow your invitation to request from a supplying PC.");
            if (TraderStyle.SecondaryButton("Browse the catalogue instead")) shopCatalogue = true;
            return;
        }
        if (service.Offers.Length == 1 && string.IsNullOrEmpty(friendSource)) friendSource = service.Offers[0].SourceId;
        ImGui.BeginDisabled(service.Active != null || service.HasPendingRequest || service.Busy);
        if (service.Offers.Length > 1 || !service.Offers.Any(o => o.SourceId == friendSource))
        {
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##RequestSupplier", service.Offers.FirstOrDefault(o => o.SourceId == friendSource)?.Label ?? "Choose a supplying PC"))
            {
                foreach (var offer in service.Offers) if (ImGui.Selectable(offer.Label + "##" + offer.SourceId, offer.SourceId == friendSource))
                { friendSource = offer.SourceId; friendCart.Clear(); confirmFriendRequest = false; }
                ImGui.EndCombo();
            }
        }
        var selected = service.Offers.FirstOrDefault(o => o.SourceId == friendSource);
        if (selected == null) { ImGui.TextDisabled("Choose which PC will supply this delivery."); ImGui.EndDisabled(); return; }
        TraderStyle.Section(selected.Label, $"Available after reservations · published {selected.UpdatedAt.ToLocalTime():g}");
        if (!confirmFriendRequest)
        {
            TraderStyle.SearchField("##RequestFilter", "Find items…", ref requestFilter);
            ImGui.Checkbox("Largest stock first", ref requestLargest);
            if (!ReferenceEquals(requestOffer, selected) || requestQuery != requestFilter || cachedRequestLargest != requestLargest)
            {
                if (requestOffer?.SourceId != selected.SourceId || requestQuery != requestFilter || cachedRequestLargest != requestLargest) requestPage = 0;
                requestOffer = selected; requestQuery = requestFilter; cachedRequestLargest = requestLargest;
                var matches = selected.Items.Where(i => i.Name.Contains(requestFilter.Trim(), StringComparison.OrdinalIgnoreCase));
                requestRows = (requestLargest ? matches.OrderByDescending(i => i.Quantity).ThenBy(i => i.Name) : matches.OrderBy(i => i.Name).ThenBy(i => i.HighQuality)).ToArray();
            }
            TraderStyle.Pagination("RequestPages", requestRows.Length, 50, ref requestPage);
            if (requestRows.Length == 0) TraderStyle.EmptyState("No matching items", "Try a different search or refresh available stock.");
            if (ImGui.BeginTable("RequestStock", 4, TraderStyle.DataTable))
            {
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2);
                ImGui.TableSetupColumn("Available", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(100));
                ImGui.TableSetupColumn("Gil / unit", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(100));
                ImGui.TableSetupColumn("Your quantity", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(160)); ImGui.TableHeadersRow();
                foreach (var item in requestRows.Skip(requestPage * 50).Take(50))
                {
                    var key = (item.ItemId, item.HighQuality); var amount = friendCart.GetValueOrDefault(key);
                    ImGui.TableNextRow(); ImGui.TableNextColumn(); ItemIcons.Draw(item.ItemId, item.HighQuality); ImGui.TextWrapped(item.Name + (item.HighQuality ? " HQ" : ""));
                    ImGui.TableNextColumn(); ImGui.TextColored(item.Quantity > 0 ? TraderStyle.Accent : TraderStyle.Muted, $"{item.Quantity:N0}");
                    ImGui.TableNextColumn(); var price = selected.Prices?.FirstOrDefault(p => p.ItemId == item.ItemId && p.HighQuality == item.HighQuality); ImGui.TextUnformatted(price == null ? "Not set" : $"{price.UnitPrice:N0}");
                    ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1); ImGui.BeginDisabled(item.Quantity == 0 && amount == 0);
                    if (ImGui.InputInt($"##request{item.ItemId}{item.HighQuality}", ref amount)) friendCart[key] = Math.Clamp(amount, 0, (int)Math.Min(item.Quantity, 1_000_000_000));
                    ImGui.EndDisabled();
                }
                ImGui.EndTable();
            }
        }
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
            ImGui.TextUnformatted($"{lines.Length} item types · {lines.Sum(i => (long)i.Quantity):N0} items selected");
            ImGui.BeginDisabled(lines.Length == 0 || stockChanged);
            if (TraderStyle.PrimaryButton("Choose recipient & review")) confirmFriendRequest = true;
            ImGui.EndDisabled(); ImGui.SameLine();
            if (TraderStyle.ActionButton("Clear quantities")) friendCart.Clear();
        }
        else
        {
            if (TraderStyle.BeginCard("RequestReview"))
            {
                TraderStyle.Section("Review your delivery");
                var quote = InvoicePricing.Quote(lines, selected.Prices ?? []);
                ImGui.TextWrapped(quote is { } total ? $"Quoted total: {total:N0} gil. Only delivered quantities will be invoiced." : "Quote unavailable: some prices are unset or the total exceeds the supported limit. Confirm pricing with the supplier before requesting.");
                foreach (var item in lines) ImGui.TextWrapped($"{item.Name}{(item.HighQuality ? " HQ" : "")} × {item.Quantity:N0}");
                ImGui.Spacing();
                var recipient = plugin.Config.Characters.FirstOrDefault(c => c.ContentId == friendRecipient);
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##DeliverTo", recipient == null ? "Choose your receiving character" : $"{recipient.Name}@{recipient.World}"))
                {
                    foreach (var character in plugin.Config.Characters.OrderBy(c => c.World).ThenBy(c => c.Name))
                        if (ImGui.Selectable($"{character.Name}@{character.World}##{character.ContentId}", friendRecipient == character.ContentId)) friendRecipient = character.ContentId;
                    ImGui.EndCombo();
                }
                if (TraderStyle.SmallAction("Refresh characters from AutoRetainer")) plugin.QueueAction(plugin.Workflow.RefreshLocalRoster);
                ImGui.TextWrapped("Both games must stay running. This will log in your recipient, travel, receive and deposit these items. AR Multi pauses for delivery.");
                ImGui.Checkbox("Enable AutoRetainer Multi Mode on this PC when finished", ref requestEnableAutoRetainer);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Optional. Unchecked leaves this PC's AR Multi Mode off after delivery. The supplier controls their own PC. This choice is saved with your request and survives reconnects.");
                ImGui.BeginDisabled(recipient == null || lines.Length == 0 || stockChanged || !plugin.Workflow.CanStartFriendDelivery);
                if (TraderStyle.PrimaryButton("Reserve stock & request delivery"))
                { var recipientId = friendRecipient; var offer = selected; var enableAr = requestEnableAutoRetainer; confirmFriendRequest = false; plugin.QueueAction(() => service.Request(offer, recipientId, lines, enableAr)); storePage = StorePage.Activity; plugin.Config.Ui.StorePage = (int)storePage; plugin.Save(); incomingHistory = false; }
                ImGui.EndDisabled(); ImGui.SameLine();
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
                    ImGui.SameLine();if(TraderStyle.ActionButton("Check submission"))plugin.QueueAction(service.ClearUnsubmittedRequest);
                    ImGui.EndDisabled();
                }
                else if(TraderStyle.ActionButton("Pause request"))plugin.QueueAction(service.Pause);
            }
            return;
        }
        if (TraderStyle.BeginCard("CurrentStoreDelivery"))
        {
            var paused = service.NeedsReconnect;
            var recovering = !paused && (!plugin.Workflow.Connected || service.Supplying && plugin.Workflow.Run is { Paused: true, Step: not CoordinatorStep.Finished });
            TraderStyle.Badge(paused ? service.PausedByUser?"PAUSED":"NEEDS ATTENTION" : recovering?"RECOVERING":active.State.ToUpperInvariant(), paused ? TraderStyle.Gold : TraderStyle.Accent);
            ImGui.SameLine(); ImGui.TextWrapped($"{(service.Supplying ? "Supplying" : "Receiving")} · {active.Recipient.Name}@{active.Recipient.World}");
            ImGui.TextWrapped(service.Supplying && plugin.Workflow.FriendDeliveryConnected ? plugin.Workflow.Status : service.Status);
            if(recovering) ImGui.TextWrapped("Waiting for both PCs, then reconciling and continuing automatically. No button press is needed.");
            if(service.RecoveryAttention.Length>0)UiTone.Wrapped(UiTone.Warning,service.RecoveryAttention);
            ImGui.BeginDisabled(service.Busy);
            if (service.NeedsReconnect && TraderStyle.ActionButton(service.PausedByUser?"Continue delivery":"Retry after resolving issue")) plugin.QueueAction(service.Reconnect);
            if (!service.NeedsReconnect && TraderStyle.ActionButton("Pause delivery")) plugin.QueueAction(()=>{plugin.Workflow.Pause("Paused by user.");service.Pause();});
            if (active.State == "queued" && TraderStyle.ConfirmButton("CancelActiveRequest", "Cancel queued request", "Cancel this request?", "Reserved stock will become available again. Completed deliveries are retained.", "Cancel request")) plugin.QueueAction(() => service.Cancel(active));
            if (active.State == "active" && service.Supplying && plugin.Workflow.FriendDeliveryConnected)
            {
                if (TraderStyle.ConfirmButton("EndDelivery", "End delivery safely", "End this delivery?", "Stop remaining transfers and reconcile completed movements before releasing the reservation.", "End delivery")) plugin.QueueAction(() => { plugin.Workflow.Pause("Ending friend delivery."); plugin.Workflow.EndPausedJob(); });
            }
            ImGui.EndDisabled();
        }
        TraderStyle.EndCard();
    }
    private void DrawFriendOrders()
    {
        var service = plugin.Friends;
        TraderStyle.Section("Delivery activity", "Queued requests and completed receipts.");
        ImGui.BeginDisabled(service.Busy);
        if (plugin.Store.Publisher != null && ImGui.RadioButton("Store deliveries · trusted PCs", incomingHistory))
        { incomingHistory = true; plugin.Billing.Refresh(); }
        if (plugin.Store.Publisher != null && plugin.Store.Readers.Count > 0) ImGui.SameLine();
        if (plugin.Store.Readers.Count > 0 && ImGui.RadioButton("My requests", !incomingHistory))
        { incomingHistory = false; plugin.QueueAction(() => service.Refresh(shopAccess?.Role == "reader" ? shopAccess : null)); }
        if (!incomingHistory && plugin.Store.Readers.Count > 1 && ImGui.BeginCombo("##RequestHistoryStore", service.SelectedAccess == null ? "Choose store" : new Uri(service.SelectedAccess.Url).Host))
        {
            foreach (var a in plugin.Store.Readers) if (ImGui.Selectable(new Uri(a.Url).Host)) plugin.QueueAction(() => service.Refresh(a));
            ImGui.EndCombo();
        }
        if (TraderStyle.ActionButton("Refresh activity"))
        { if (incomingHistory && plugin.Store.Publisher != null) plugin.Billing.Refresh(); else plugin.QueueAction(() => service.Refresh()); }
        ImGui.EndDisabled();
        if (incomingHistory) { plugin.Billing.EnsureLoaded(); ImGui.TextDisabled(plugin.Billing.SharingStatus); }
        var orders = incomingHistory ? plugin.Billing.Current ? plugin.Billing.Activity : [] : service.RequestedOrders;
        if (orders.Length == 0) ImGui.TextDisabled(service.Busy ? "Loading requests…" : "No requests loaded. Refresh to check for recent deliveries.");
        if (!ReferenceEquals(orderSource, orders))
        { orderSource = orders; orderRows = orders.OrderByDescending(o => o.State is "queued" or "active").ThenByDescending(o => o.CreatedAt).ToArray(); }
        TraderStyle.Pagination("OrderPages", orderRows.Length, 25, ref orderPage);
        foreach (var order in orderRows.Skip(orderPage * 25).Take(25))
        {
            if (!ImGui.CollapsingHeader($"{order.Recipient.Name} · {order.State} · {order.CreatedAt.ToLocalTime():g}###{order.Id}")) continue;
            foreach (var item in order.Items) ImGui.TextWrapped($"{item.Name}{(item.HighQuality ? " HQ" : "")} × {item.Quantity:N0} requested");
            ImGui.BeginDisabled(service.Busy);
            if (incomingHistory && order.HostPeer != plugin.Config.Workflow.PeerId) ImGui.TextDisabled("Delivery runs on the other supplying PC. Invoice it from Stores → Invoices once completed.");
            if (order.State == "queued" && (!incomingHistory || order.HostPeer == plugin.Config.Workflow.PeerId) && TraderStyle.ConfirmButton(order.Id.ToString(), "Cancel request", "Cancel this request?", "Its reserved stock will be released.", "Cancel request")) plugin.QueueAction(() => service.Cancel(order));
            ImGui.EndDisabled();
            if (order.Receipt is not { } json) continue;
            try
            {
                if (!receiptCache.TryGetValue(json, out var receipt))
                {
                    if (receiptCache.Count >= 100) receiptCache.Clear();
                    receipt = Newtonsoft.Json.JsonConvert.DeserializeObject<TradeReceipt>(json, new Newtonsoft.Json.JsonSerializerSettings { MaxDepth = 32, TypeNameHandling = Newtonsoft.Json.TypeNameHandling.None });
                    receiptCache[json] = receipt;
                }
                if (receipt?.Items == null) continue;
                ImGui.TextWrapped(receipt.Outcome);
                foreach (var item in receipt.Items.Take(50))
                {
                    var name = order.Items.FirstOrDefault(i => i.ItemId == item.ItemId && i.HighQuality == item.HighQuality)?.Name ?? $"Item {item.ItemId}";
                    ImGui.TextWrapped($"{name}{(item.HighQuality ? " HQ" : "")}: {item.Delivered:N0} delivered · {item.Shortage:N0} short");
                }
            }
            catch (Newtonsoft.Json.JsonException) { UiTone.Wrapped(UiTone.Warning, "This receipt could not be displayed. The supplying PC retains its local Past Trades record."); }
        }
    }
}
