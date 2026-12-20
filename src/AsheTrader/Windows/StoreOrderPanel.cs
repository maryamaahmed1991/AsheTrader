using AsheTrader.Core.Store;
using AsheTrader.Core.Ui;
using AsheTrader.Store;
using AsheTrader.Workflow;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private Guid selectedOrder;
    private string orderFilter = "";
    private int orderStateFilter;
    private long nextOrderRefresh;
    private static readonly string[] OrderMilestones = ["Reserved", "Delivered", "Invoiced", "Payment ready", "Paid"];

    private void DrawFriendOrders()
    {
        var service = plugin.Friends;
        var canManage = plugin.Billing.Access != null;
        if (!canManage) incomingHistory = false;
        if (plugin.Store.Readers.Count == 0 && canManage) incomingHistory = true;
        TraderStyle.Section("Orders");
        if (canManage && plugin.Store.Readers.Count > 0)
        {
            var side = incomingHistory ? 0 : 1;
            if (TraderStyle.Tabs("OrderSide", ["Store deliveries", "My requests"], ref side))
            { incomingHistory = side == 0; selectedOrder = Guid.Empty; orderPage = 0; nextOrderRefresh = 0; }
        }
        if (!incomingHistory && plugin.Store.Readers.Count > 0)
        {
            if (shopAccess?.Role != "reader" || !plugin.Store.Readers.Contains(shopAccess)) shopAccess = plugin.Store.Readers[0];
            TraderStyle.FieldLabel("Store");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##OrderStore", shopAccess.DisplayName))
            {
                foreach (var a in plugin.Store.Readers)
                    if (ImGui.Selectable(a.DisplayName + "##" + a.Url, a == shopAccess))
                    { shopAccess = a; selectedOrder = Guid.Empty; orderPage = 0; nextOrderRefresh = 0; }
                ImGui.EndCombo();
            }
            plugin.OwedInvoices.EnsureLoaded(shopAccess);
        }
        ImGui.BeginDisabled(incomingHistory ? plugin.Billing.Busy : service.Busy);
        if (TraderStyle.SecondaryButton("Refresh orders")) nextOrderRefresh = 0;
        ImGui.EndDisabled();
        TraderStyle.NextAction("Help"); StoreHelp("OrdersHelp", "Following an order", "Stock is reserved when a request is accepted. Completed deliveries retain actual quantities and any shortfall. The owner issues an invoice, prepares its payment listing and records payment manually. Select an order below to see its next action.");
        if (incomingHistory) plugin.Billing.EnsureLoaded();
        else if (!service.Busy && shopAccess?.Role == "reader" && Environment.TickCount64 >= nextOrderRefresh)
        { nextOrderRefresh = Environment.TickCount64 + 30000; var access = shopAccess; plugin.QueueAction(() => service.Refresh(access)); }
        // Never render another store's cached orders during a switch.
        var orders = incomingHistory ? plugin.Billing.Current ? plugin.Billing.Activity : []
            : service.RequestedOrdersUrl == shopAccess?.Url ? service.RequestedOrders : [];
        if (incomingHistory && nextOrderRefresh == 0 && !plugin.Billing.Busy)
        { nextOrderRefresh = Environment.TickCount64 + 30000; plugin.Billing.Refresh(); }
        if (!ReferenceEquals(orderSource, orders))
        { orderSource = orders; orderRows = orders.OrderByDescending(o => o.State is "queued" or "active").ThenByDescending(o => o.CreatedAt).ToArray(); }
        if (BeginStoreFilters("OrderFilters"))
        {
            if (TraderStyle.SearchField("##OrderSearch", "Find a recipient, item or order…", ref orderFilter)) orderPage = 0;
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1);
            if (ImGui.Combo("##OrderState", ref orderStateFilter, "All orders\0In progress\0Finished\0Cancelled\0")) orderPage = 0;
            TraderStyle.Tooltip("Filter delivery status"); ImGui.EndTable();
        }
        var filtered = orderRows.Where(o => (orderStateFilter == 0 || orderStateFilter == 1 && o.State is "queued" or "active"
                || orderStateFilter == 2 && o.State == "completed" || orderStateFilter == 3 && o.State == "cancelled")
            && (string.IsNullOrWhiteSpace(orderFilter) || $"{o.Recipient.Name}@{o.Recipient.World} {o.Id}".Contains(orderFilter.Trim(), StringComparison.OrdinalIgnoreCase)
                || o.Items.Any(i => i.Name.Contains(orderFilter.Trim(), StringComparison.OrdinalIgnoreCase)))).ToArray();
        if (filtered.Length == 0)
        { TraderStyle.EmptyState("No matching orders", service.Busy || plugin.Billing.Busy ? "Loading deliveries…" : "Requests appear here after reserving stock. Try another filter or refresh."); return; }
        TraderStyle.Pagination("OrderPages", filtered.Length, 20, ref orderPage);
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(650);
        if (ImGui.BeginTable("OrderList", wide ? 4 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, TraderStyle.ListHeight(selectedOrder == Guid.Empty ? 48 : 260, 140, 380))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Recipient", ImGuiTableColumnFlags.WidthStretch, 2);
            ImGui.TableSetupColumn("Delivery", ImGuiTableColumnFlags.WidthStretch, 1);
            if (wide) { ImGui.TableSetupColumn("Items", ImGuiTableColumnFlags.WidthStretch, 1); ImGui.TableSetupColumn("Requested", ImGuiTableColumnFlags.WidthStretch, 1.5f); }
            ImGui.TableHeadersRow();
            foreach (var order in filtered.Skip(orderPage * 20).Take(20))
            {
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                if (ImGui.Selectable(order.Recipient.Name + "##" + order.Id, selectedOrder == order.Id, ImGuiSelectableFlags.SpanAllColumns)) selectedOrder = order.Id;
                ImGui.TextDisabled(order.Recipient.World);
                ImGui.TableNextColumn();
                if (CurrentOrderPresentation(order) is { } presentation)
                    TraderStyle.Badge(presentation.Label, presentation.State is ActivityState.Attention or ActivityState.Paused ? TraderStyle.Gold
                        : presentation.State == ActivityState.Waiting ? TraderStyle.Muted : TraderStyle.Accent);
                else
                {
                    var outcome = ReadOrderReceipt(order)?.Outcome;
                    TraderStyle.Badge(FriendDeliveryPresentation.OrderLabel(order.State, outcome),
                        order.State == "cancelled" || order.State == "completed" && outcome == "Ended" ? TraderStyle.Muted
                            : order.State == "completed" ? TraderStyle.Success : TraderStyle.Accent);
                }
                if (!wide) ImGui.TextDisabled(order.CreatedAt.ToLocalTime().ToString("g"));
                if (wide) { ImGui.TableNextColumn(); ImGui.TextUnformatted($"{order.Items.Length} types"); ImGui.TableNextColumn(); ImGui.TextUnformatted(order.CreatedAt.ToLocalTime().ToString("g")); }
            }
            ImGui.EndTable();
        }
        var chosen = filtered.FirstOrDefault(o => o.Id == selectedOrder);
        if (chosen == null) { ImGui.TextDisabled("Select an order for delivered amounts, its invoice and next action."); return; }
        ImGui.Separator(); ImGui.PushID(chosen.Id.ToString());
        if (TraderStyle.SmallAction("Close order details")) selectedOrder = Guid.Empty;
        DrawOrderDetails(chosen);
        ImGui.PopID();
    }

    private TradeReceipt? ReadOrderReceipt(FriendOrder order)
    {
        if (order.Receipt is not { } json) return null;
        if (receiptCache.TryGetValue(json, out var receipt)) return receipt;
        if (receiptCache.Count >= 100) receiptCache.Clear();
        try { receipt = Newtonsoft.Json.JsonConvert.DeserializeObject<TradeReceipt>(json, new Newtonsoft.Json.JsonSerializerSettings() { MaxDepth = 32, TypeNameHandling = Newtonsoft.Json.TypeNameHandling.None }); }
        catch (Newtonsoft.Json.JsonException) { receipt = null; }
        receiptCache[json] = receipt;
        return receipt;
    }

    private FriendDeliveryPresentation? CurrentOrderPresentation(FriendOrder order) =>
        order.Id == plugin.Friends.Active?.Id && order.State is "queued" or "active"
            ? FriendDeliveryStatus.Read(plugin.Friends, plugin.Workflow) : null;

    private void DrawOrderDetails(FriendOrder order)
    {
        var billing = plugin.Billing;
        var issued = incomingHistory && billing.Current ? billing.Invoices.FirstOrDefault(i => i.RequestIds.Contains(order.Id)) : null;
        var owed = !incomingHistory ? plugin.OwedInvoices.Snapshot?.Items.FirstOrDefault(i => i.RequestIds.Contains(order.Id)) : null;
        var listing = issued == null ? null : billing.Listings.Where(l => l.InvoiceId == issued.Id && l.State != "cancelled").OrderByDescending(l => l.CreatedAt).FirstOrDefault();
        var paid = issued?.Paid == true || owed?.Paid == true;
        var paymentReady = listing?.State == "created" || owed?.Payment?.State == "created";
        var invoiced = issued != null || owed != null;
        var receipt = ReadOrderReceipt(order);
        var ended = order.State == "completed" && receipt?.Outcome == "Ended";
        TraderStyle.Section($"{order.Recipient.Name}@{order.Recipient.World}", $"Order {order.Id.ToString()[..8]} · {order.CreatedAt.ToLocalTime():g}");
        if (ended) TraderStyle.Badge("Ended · confirmed deliveries retained", TraderStyle.Muted);
        else if (order.State != "cancelled")
            TraderStyle.Journey("OrderJourney", OrderMilestones, paid ? 5 : paymentReady ? 4 : invoiced ? 3 : order.State == "completed" ? 2 : 1, listing?.State == "attention" || owed?.Payment?.State == "attention");
        else TraderStyle.Badge("Cancelled · reservation released", TraderStyle.Muted);
        if (order.State is "queued" or "active")
            ImGui.TextWrapped(CurrentOrderPresentation(order)?.Detail ?? (order.State == "queued"
                ? "Stock is reserved. Delivery waits until both clients are ready."
                : "Delivery is running. Confirmed quantities will appear when its receipt is published."));

        if (order.Receipt != null && receipt == null) UiTone.Wrapped(UiTone.Warning, "Receipt unavailable. The supplier retains its Past Trades record.");
        if (receipt != null) ImGui.TextWrapped(receipt.Outcome);
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(650);
        if (ImGui.BeginTable("OrderAmounts", wide ? 4 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, TraderStyle.Px(190))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2);
            if (wide) { ImGui.TableSetupColumn("Requested"); ImGui.TableSetupColumn("Delivered"); ImGui.TableSetupColumn("Shortfall"); }
            else ImGui.TableSetupColumn("Quantities", ImGuiTableColumnFlags.WidthStretch, 1.3f);
            ImGui.TableHeadersRow();
            foreach (var item in order.Items)
            {
                var actual = receipt?.Items?.FirstOrDefault(i => i.ItemId == item.ItemId && i.HighQuality == item.HighQuality);
                var delivered = actual == null ? "—" : $"{actual.Delivered:N0}";
                var shortage = actual == null ? "—" : $"{actual.Shortage:N0}";
                ImGui.TableNextRow(); ImGui.TableNextColumn(); ItemIcons.Draw(item.ItemId, item.HighQuality); ImGui.TextWrapped(item.Name + (item.HighQuality ? " · HQ" : ""));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(wide ? $"{item.Quantity:N0}" : $"Requested: {item.Quantity:N0}");
                if (wide) ImGui.TableNextColumn();
                ImGui.TextUnformatted(wide ? delivered : "Delivered: " + delivered);
                if (wide) ImGui.TableNextColumn();
                ImGui.TextColored(actual?.Shortage > 0 ? TraderStyle.Gold : TraderStyle.Muted,
                    wide ? shortage : "Shortfall: " + shortage);
            }
            ImGui.EndTable();
        }
        if (invoiced)
        {
            ImGui.TextColored(TraderStyle.Accent, $"Invoice total: {issued?.Total ?? owed!.Total:N0} gil · {(paid ? "Paid" : "Unpaid")}");
            if (TraderStyle.PrimaryButton(paymentReady && !paid ? "View payment details" : "View invoice"))
            {
                plugin.Config.Ui.InvoiceSide = incomingHistory ? 0 : 1;
                if (issued != null) { selectedInvoice = issued.Id; invoiceView = 0; invoiceViewInitialized = true; plugin.Config.Ui.InvoiceView = 0; invoiceStateFilter = 0; invoiceFilter = ""; }
                else { owedAccess = shopAccess; selectedOwedInvoice = owed!.Id; owedStateFilter = 3; owedFilter = ""; }
                OpenStorePage(StorePage.Invoices); plugin.Save();
            }
        }
        else if (order.State == "completed")
        {
            var billable = incomingHistory ? billing.Requests.FirstOrDefault(r => r.Id == order.Id && r.InvoiceId == null) : null;
            if (billable != null && TraderStyle.PrimaryButton("Create invoice for this delivery"))
            {
                invoiceSelection.Clear(); invoiceSelection.Add(order.Id); invoiceFriend = billable.ReaderId; reviewedRequests = null;
                invoiceFilter = ""; invoiceView = 1; invoiceViewInitialized = true; plugin.Config.Ui.InvoiceView = 1; plugin.Config.Ui.InvoiceSide = 0; OpenStorePage(StorePage.Invoices); plugin.Save();
            }
            else if (!incomingHistory) ImGui.TextWrapped(plugin.OwedInvoices.Error.Length > 0 ? "Invoice status could not be refreshed. Open Invoices to retry." : "No invoice loaded for this delivery yet. The store owner issues it after delivery.");
        }
        ImGui.BeginDisabled(plugin.Friends.Busy);
        if (order.State == "queued" && (!incomingHistory || order.HostPeer == plugin.Config.Workflow.PeerId)
            && TraderStyle.ConfirmButton("CancelOrder", "Cancel queued request", "Cancel this request?", "Its reserved stock will be released.", "Cancel request")) plugin.QueueAction(() => plugin.Friends.Cancel(order));
        ImGui.EndDisabled();
        if (TraderStyle.SmallAction("Copy order ID")) ImGui.SetClipboardText(order.Id.ToString());
    }
}
