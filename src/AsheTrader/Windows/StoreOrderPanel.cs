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
    private readonly SnapshotView<(FriendOrder[] Orders, string Search, int State), FriendOrder[]> orderResults = new(static key =>
    {
        var term = key.Search.Trim();
        if (key.State == 0 && term.Length == 0) return key.Orders;
        return key.Orders.Where(o => (key.State == 0 || key.State == 1 && o.State is "queued" or "active"
                || key.State == 2 && o.State == "completed" || key.State == 3 && o.State == "cancelled")
            && (term.Length == 0 || $"{o.Recipient.Name}@{o.Recipient.World} {o.Id}".Contains(term, StringComparison.OrdinalIgnoreCase)
                || o.Items.Any(i => i.Name.Contains(term, StringComparison.OrdinalIgnoreCase)))).ToArray();
    });
    private long nextOrderRefresh;
    private int orderDetailView;
    private int orderHistoryPage;
    private bool orderHistoryIssues;
    private Guid detailOrderId;
    private FriendOrder? detailEvidenceSource;
    private OrderDeliveryQuantities? detailQuantities;
    private (long Sequence, DateTimeOffset At, string Kind, string Side, string Detail)[] detailEvents = [];
    private (long Sequence, DateTimeOffset At, string Kind, string Side, string Detail)[] detailIssueEvents = [];
    private static readonly string[] OrderMilestones = ["Reserved", "Delivered", "Invoiced", "Payment ready", "Paid"];

    private void DrawFriendOrders()
    {
        var service = plugin.Friends;
        var canManage = plugin.Billing.Access != null;
        if (!canManage) incomingHistory = false;
        if (plugin.Store.Readers.Count == 0 && canManage) incomingHistory = true;
        var browsing = selectedOrder == Guid.Empty;
        if (browsing && canManage && plugin.Store.Readers.Count > 0)
        {
            var side = incomingHistory ? 0 : 1;
            if (TraderStyle.Tabs("OrderSide", ["Store deliveries", "My requests"], ref side))
            { incomingHistory = side == 0; selectedOrder = Guid.Empty; orderPage = 0; nextOrderRefresh = 0; }
        }
        if (!incomingHistory && plugin.Store.Readers.Count > 0)
        {
            if (shopAccess?.Role != "reader" || !plugin.Store.Readers.Contains(shopAccess)) shopAccess = plugin.Store.Readers[0];
            if (browsing)
            {
                var toolbar = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(540)
                    && ImGui.BeginTable("OrderStoreToolbar", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings);
                if (toolbar)
                {
                    ImGui.TableSetupColumn("Store", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Refresh", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(220));
                    ImGui.TableNextColumn();
                }
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##OrderStore", shopAccess.DisplayName))
                {
                    foreach (var a in plugin.Store.Readers)
                        if (ImGui.Selectable(a.DisplayName + "##" + a.Url, a == shopAccess))
                        { shopAccess = a; selectedOrder = Guid.Empty; orderPage = 0; nextOrderRefresh = 0; }
                    ImGui.EndCombo();
                }
                TraderStyle.Tooltip("Store whose requests you are viewing");
                if (toolbar) ImGui.TableNextColumn();
                DrawOrderRefresh();
                if (toolbar) ImGui.EndTable();
            }
            plugin.OwedInvoices.EnsureLoaded(shopAccess);
        }
        else if (browsing) DrawOrderRefresh();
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
        if (!browsing)
        {
            if (TraderStyle.SecondaryButton("Back to orders")) { selectedOrder = Guid.Empty; return; }
            TraderStyle.NextAction("Refresh orders"); DrawOrderRefresh();
            ImGui.Separator();
            var selected = orderRows.FirstOrDefault(o => o.Id == selectedOrder);
            if (selected == null)
            {
                TraderStyle.EmptyState("Order not in this snapshot", "Refresh orders to load its latest state, or return to the order list.");
                return;
            }
            DrawSelectedOrder(selected);
            return;
        }
        if (BeginStoreFilters("OrderFilters"))
        {
            if (TraderStyle.SearchField("##OrderSearch", "Find a recipient, item or order…", ref orderFilter)) orderPage = 0;
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1);
            if (ImGui.Combo("##OrderState", ref orderStateFilter, "All orders\0In progress\0Finished\0Cancelled\0")) orderPage = 0;
            TraderStyle.Tooltip("Filter delivery status"); ImGui.EndTable();
        }
        var filtered = orderResults.Get((orderRows, orderFilter, orderStateFilter));
        if (filtered.Length == 0)
        { TraderStyle.EmptyState("No matching orders", service.Busy || plugin.Billing.Busy ? "Loading deliveries…" : "Requests appear here after reserving stock. Try another filter or refresh."); return; }
        TraderStyle.Pagination("OrderPages", filtered.Length, 20, ref orderPage);
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(950);
        if (ImGui.BeginTable("OrderList", wide ? 4 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY,
            new(0, TraderStyle.ListHeight(48, 120, 380))))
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
                if (order.State == "active" && order.Control?.StopRequestedAt != null)
                    TraderStyle.Badge(OrderStopPresentation.Create(order.Control.HostStoppedAt != null,
                        order.Control.GuestStoppedAt != null).Label, TraderStyle.Muted);
                else if (CurrentOrderPresentation(order) is { } presentation)
                    TraderStyle.Badge(presentation.Label, presentation.State is ActivityState.Attention or ActivityState.Paused ? TraderStyle.Gold
                        : presentation.State == ActivityState.Waiting ? TraderStyle.Muted : TraderStyle.Accent);
                else
                {
                    var outcome = ReadReceipt(order.Receipt)?.Outcome;
                    TraderStyle.Badge(FriendDeliveryPresentation.OrderLabel(order.State, outcome),
                        order.State == "cancelled" || order.State == "completed" && outcome == "Ended" ? TraderStyle.Muted
                            : order.State == "completed" ? TraderStyle.Success : TraderStyle.Accent);
                }
                if (!wide) ImGui.TextDisabled(order.CreatedAt.ToLocalTime().ToString("g"));
                if (wide) { ImGui.TableNextColumn(); ImGui.TextUnformatted($"{order.Items.Length} types"); ImGui.TableNextColumn(); ImGui.TextUnformatted(order.CreatedAt.ToLocalTime().ToString("g")); }
            }
            ImGui.EndTable();
        }
        ImGui.TextDisabled("Select an order for delivered amounts, its history and next action.");
    }

    private void DrawSelectedOrder(FriendOrder chosen)
    {
        // An in-flight local update may be newer than the periodically refreshed order list.
        if (plugin.Friends.Active is { } active && active.Id == chosen.Id && chosen.State is ("queued" or "active")
            && active.Control != null && (chosen.Control == null
                || (active.Control.Progress?.UpdatedAt ?? DateTimeOffset.MinValue) > (chosen.Control.Progress?.UpdatedAt ?? DateTimeOffset.MinValue)
                || (active.Control.Events?.LastOrDefault()?.Sequence ?? 0) > (chosen.Control.Events?.LastOrDefault()?.Sequence ?? 0)))
            chosen = active;
        ImGui.PushID(chosen.Id.ToString());
        DrawOrderDetails(chosen);
        ImGui.PopID();
    }

    private void DrawOrderRefresh()
    {
        ImGui.BeginDisabled(incomingHistory ? plugin.Billing.Busy : plugin.Friends.Busy);
        if (TraderStyle.SecondaryButton("Refresh orders")) nextOrderRefresh = 0;
        ImGui.EndDisabled();
        TraderStyle.NextAction("Help"); StoreHelp("OrdersHelp", "Following an order", "Stock is reserved when a request is accepted. Saved progress shows confirmed deliveries, including partial deliveries. History records recovery and stop acknowledgments. Only confirmed amounts in the final receipt can be invoiced; unverified movement is excluded.");
    }

    // Snapshot strings already have stable identities. Avoid hashing the full
    // JSON body for every visible order, and release it when the response expires.
    private sealed record ParsedReceipt(TradeReceipt? Value);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, ParsedReceipt> receipts = new();
    private TradeReceipt? ReadReceipt(string? json) => json == null ? null : receipts.GetValue(json, static body =>
    {
        try { return new(Newtonsoft.Json.JsonConvert.DeserializeObject<TradeReceipt>(body, new Newtonsoft.Json.JsonSerializerSettings() { MaxDepth = 32, TypeNameHandling = Newtonsoft.Json.TypeNameHandling.None })); }
        catch (Newtonsoft.Json.JsonException) { return new(null); }
    }).Value;

    private FriendDeliveryPresentation? CurrentOrderPresentation(FriendOrder order)
    {
        if (order.Id == plugin.Friends.Active?.Id && order.State is "queued" or "active")
            return FriendDeliveryStatus.Read(plugin.Friends, plugin.Workflow);
        if (order.State != "active") return null;
        var status = order.Control?.Events?.LastOrDefault(e => e.Kind is "working" or "waiting" or "recovering" or "attention");
        return status == null ? null : new FriendDeliveryPresentation(
            status.Kind == "attention" ? ActivityState.Attention : status.Kind == "recovering" ? ActivityState.Recovering
                : status.Kind == "waiting" ? ActivityState.Waiting : ActivityState.Working,
            status.Kind == "attention" ? "Needs attention" : status.Kind == "recovering" ? "Recovering automatically"
                : status.Kind == "waiting" ? "Waiting" : "Delivering", status.Detail, false);
    }

    private void DrawOrderDetails(FriendOrder order)
    {
        if (detailOrderId != order.Id)
        { detailOrderId = order.Id; orderDetailView = 0; orderHistoryPage = 0; orderHistoryIssues = false; }
        if (!ReferenceEquals(detailEvidenceSource, order))
        {
            detailEvidenceSource = order;
            detailQuantities = OrderDeliveryQuantities.Create(order.Items, order.Receipt,
                order.Control?.Progress?.Receipt, order.Control?.Progress?.HasUncertain == true);
            detailEvents = order.Control?.Events?.OrderByDescending(e => e.Sequence).Take(40)
                .Select(e => (e.Sequence, e.At, e.Kind, e.Side, e.Detail)).ToArray() ?? [];
            detailIssueEvents = detailEvents.Where(e => OrderEventPresentation.Create(e.Kind).Issue).ToArray();
        }
        var quantities = detailQuantities!;
        var billing = plugin.Billing;
        var issued = incomingHistory && billing.Current ? billing.Invoices.FirstOrDefault(i => i.RequestIds.Contains(order.Id)) : null;
        var owed = !incomingHistory ? plugin.OwedInvoices.Snapshot?.Items.FirstOrDefault(i => i.RequestIds.Contains(order.Id)) : null;
        var listing = issued == null ? null : latestListings.Get(billing.Listings).GetValueOrDefault(issued.Id);
        var paid = issued?.Paid == true || owed?.Paid == true;
        var paymentReady = listing?.State == "created" || owed?.Payment?.State == "created";
        var invoiced = issued != null || owed != null;
        var receipt = ReadReceipt(order.Receipt);
        var ended = order.State == "completed" && receipt?.Outcome == "Ended";
        var stopping = order.State == "active" && order.Control?.StopRequestedAt != null;
        TraderStyle.Section($"{order.Recipient.Name}@{order.Recipient.World}",
            $"{(incomingHistory ? "Store delivery" : shopAccess?.DisplayName ?? "My request")} · Order {order.Id.ToString()[..8]} · {order.CreatedAt.ToLocalTime():g}");
        if (stopping)
        {
            var stop = OrderStopPresentation.Create(order.Control!.HostStoppedAt != null, order.Control.GuestStoppedAt != null);
            TraderStyle.Badge(stop.Label, TraderStyle.Muted);
            ImGui.TextWrapped(stop.Detail);
            UiTone.Wrapped(TraderStyle.Muted, $"Supplier: {(order.Control.HostStoppedAt != null ? "stopped" : "awaiting acknowledgment")} · Recipient: {(order.Control.GuestStoppedAt != null ? "stopped" : "awaiting acknowledgment")}");
        }
        else if (ended) TraderStyle.Badge("Ended · confirmed deliveries retained", TraderStyle.Muted);
        else if (order.State != "cancelled")
            TraderStyle.Journey("OrderJourney", OrderMilestones, paid ? 5 : paymentReady ? 4 : invoiced ? 3 : order.State == "completed" ? 2 : 1, listing?.State == "attention" || owed?.Payment?.State == "attention");
        else TraderStyle.Badge("Cancelled · reservation released", TraderStyle.Muted);
        if (!stopping && order.State is ("queued" or "active"))
            ImGui.TextWrapped(CurrentOrderPresentation(order)?.Detail ?? (order.State == "queued"
                ? "Stock is reserved. Delivery waits until both clients are ready."
                : "Delivery is running. Confirmed quantities below come from the supplier's latest saved progress."));

        if (quantities.InvalidEvidence || order.Receipt != null && receipt == null)
            UiTone.Wrapped(UiTone.Warning, "Saved quantities could not be read. No amounts are assumed; the supplier retains its Past Trades record.");
        if (quantities.HasUncertain)
            UiTone.Wrapped(UiTone.Warning, "Some item movement is unverified. It is excluded from confirmed quantities and invoice amounts until checked.");
        if (order.Control?.Progress?.UpdatedAt is { } savedAt)
            ImGui.TextDisabled($"Progress saved {savedAt.ToLocalTime():g} · updates may arrive after the in-game trade.");
        else if (order.State == "active" && order.Receipt == null)
            ImGui.TextDisabled("No delivery checkpoint has been saved yet. A dash means unknown, not zero.");
        if (receipt != null && !ended) ImGui.TextWrapped(receipt.Outcome);
        TraderStyle.Tabs("OrderDetails", ["Items", "History"], ref orderDetailView);
        if (orderDetailView == 0) DrawOrderAmounts(quantities, order.State == "completed");
        else DrawOrderHistory(order);

        DrawOrderInvoice(order, quantities, issued, owed, paid, paymentReady, invoiced);
        if (!stopping && plugin.Friends.CanStopDelivery(order)
            && TraderStyle.ConfirmButton("StopOrder", "End delivery…", "End this delivery?",
                "Remaining work will end. Confirmed partial deliveries are kept for invoicing. The other client will stop when it is online and receives the saved request.", "End delivery"))
            plugin.QueueAction(() => plugin.Friends.StopDelivery(order));
        ImGui.BeginDisabled(plugin.Friends.Busy);
        if (order.State == "queued" && (!incomingHistory || order.HostPeer == plugin.Config.Workflow.PeerId)
            && TraderStyle.ConfirmButton("CancelOrder", "Cancel queued request", "Cancel this request?", "Its reserved stock will be released.", "Cancel request")) plugin.QueueAction(() => plugin.Friends.Cancel(order));
        ImGui.EndDisabled();
        if (TraderStyle.SmallAction("Copy order ID")) ImGui.SetClipboardText(order.Id.ToString());
    }

    private void DrawOrderAmounts(OrderDeliveryQuantities quantities, bool finished)
    {
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(650);
        var rowHeight = wide ? Math.Max(ImGui.GetTextLineHeightWithSpacing(), TraderStyle.Px(30))
            : ImGui.GetTextLineHeightWithSpacing() * 3 + TraderStyle.Px(12);
        var height = Math.Min(TraderStyle.Px(230), (Math.Max(1, quantities.Items.Length) + 1) * rowHeight + TraderStyle.Px(12));
        if (ImGui.BeginTable("OrderAmounts", wide ? 4 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, height)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 2);
            if (wide) { ImGui.TableSetupColumn("Requested"); ImGui.TableSetupColumn("Confirmed"); ImGui.TableSetupColumn(finished ? "Shortfall" : "Remaining"); }
            else ImGui.TableSetupColumn("Quantities", ImGuiTableColumnFlags.WidthStretch, 1.3f);
            ImGui.TableHeadersRow();
            foreach (var item in quantities.Items)
            {
                var delivered = item.Confirmed is { } confirmed ? $"{confirmed:N0}" : "—";
                var remaining = item.Remaining is { } left ? $"{left:N0}" : "—";
                ImGui.TableNextRow(); ImGui.TableNextColumn(); ItemIcons.Draw(item.ItemId, item.HighQuality); ImGui.TextWrapped(item.Name + (item.HighQuality ? " · HQ" : ""));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(wide ? $"{item.Requested:N0}" : $"Requested: {item.Requested:N0}");
                if (wide) ImGui.TableNextColumn();
                ImGui.TextColored(item.Confirmed > 0 ? TraderStyle.Success : TraderStyle.Muted, wide ? delivered : "Confirmed: " + delivered);
                if (wide) ImGui.TableNextColumn();
                ImGui.TextColored(finished && item.Remaining > 0 ? TraderStyle.Gold : TraderStyle.Muted,
                    wide ? remaining : (finished ? "Shortfall: " : "Remaining: ") + remaining);
            }
            ImGui.EndTable();
        }
        UiTone.Wrapped(TraderStyle.Muted, finished ? "Invoice amounts use confirmed deliveries only." : "Remaining includes any unverified movement. Invoicing becomes available after the final receipt is saved.");
    }

    private void DrawOrderHistory(FriendOrder order)
    {
        if (detailEvents.Length == 0)
        {
            TraderStyle.EmptyState("No shared milestones yet", order.State is "completed" or "cancelled"
                ? "Older deliveries may only have a final receipt. Check the supplier's Past Trades for local details."
                : "Client milestones appear here as they are saved to this store.");
            return;
        }
        if (TraderStyle.Toggle("Issues & recovery only", ref orderHistoryIssues)) orderHistoryPage = 0;
        var history = orderHistoryIssues ? detailIssueEvents : detailEvents;
        if (history.Length == 0) { ImGui.TextDisabled("No issues or recovery steps recorded."); return; }
        TraderStyle.Pagination("OrderHistoryPages", history.Length, 10, ref orderHistoryPage);
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(650);
        if (ImGui.BeginTable("OrderHistory", wide ? 3 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY,
            new(0, TraderStyle.Px(230))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(wide ? 135 : 95));
            if (wide) ImGui.TableSetupColumn("Client", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(105));
            ImGui.TableSetupColumn("What happened", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();
            foreach (var entry in history.Skip(orderHistoryPage * 10).Take(10))
            {
                var presentation = OrderEventPresentation.Create(entry.Kind);
                var side = entry.Side == "host" ? "Supplier" : entry.Side == "guest" ? "Recipient" : "Store";
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                ImGui.TextUnformatted(entry.At.ToLocalTime().ToString("MMM d"));
                ImGui.TextDisabled(entry.At.ToLocalTime().ToString("HH:mm:ss"));
                if (wide) { ImGui.TableNextColumn(); ImGui.TextUnformatted(side); }
                ImGui.TableNextColumn();
                ImGui.TextColored(presentation.Success ? TraderStyle.Success : presentation.Issue ? TraderStyle.Gold : TraderStyle.Accent,
                    wide ? presentation.Label : $"{side} · {presentation.Label}");
                if (!string.IsNullOrWhiteSpace(entry.Detail)) ImGui.TextWrapped(entry.Detail);
            }
            ImGui.EndTable();
        }
        ImGui.TextDisabled("Latest saved milestones · newest first. Repeated waiting updates are grouped.");
    }

    private void DrawOrderInvoice(FriendOrder order, OrderDeliveryQuantities quantities, StoreInvoice? issued,
        OwedInvoice? owed, bool paid, bool paymentReady, bool invoiced)
    {
        var billing = plugin.Billing;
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
        else if (order.State == "completed" && quantities.CanInvoice)
        {
            var billable = incomingHistory ? billing.Requests.FirstOrDefault(r => r.Id == order.Id && r.InvoiceId == null) : null;
            if (billable != null && TraderStyle.PrimaryButton("Create invoice for this delivery"))
            {
                invoiceSelection.Clear(); invoiceSelection.Add(order.Id); invoiceFriend = billable.ReaderId; reviewedRequests = null;
                invoiceFilter = ""; invoiceView = 1; invoiceViewInitialized = true; plugin.Config.Ui.InvoiceView = 1; plugin.Config.Ui.InvoiceSide = 0; OpenStorePage(StorePage.Invoices); plugin.Save();
            }
            else if (!incomingHistory) ImGui.TextWrapped(plugin.OwedInvoices.Error.Length > 0 ? "Invoice status could not be refreshed. Open Invoices to retry." : "No invoice loaded for this delivery yet. The store owner issues it after delivery.");
        }
        else if (order.State == "completed" && !quantities.InvalidEvidence)
            ImGui.TextDisabled("No confirmed items to invoice for this delivery.");
    }
}
