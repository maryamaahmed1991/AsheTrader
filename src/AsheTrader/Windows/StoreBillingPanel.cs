using AsheTrader.Core.Store;
using AsheTrader.Core.Ui;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private readonly HashSet<Guid> invoiceSelection = [];
    private string invoiceFriend = "", invoiceFilter = "";
    private bool showInvoiced;
    private Guid draftInvoiceId = Guid.NewGuid();
    private Guid[]? reviewedRequests;
    private ItemPrice[] reviewedPrices = [];
    private int invoicePage;
    private readonly Dictionary<(uint, bool), int> legacyPrices = [];
    private readonly Dictionary<BillableRequest, InvoiceLine[]> deliveryLines = new(ReferenceEqualityComparer.Instance);
    private BillableRequest[]? lineSource;
    private PriceBook? linePrices;
    private sealed record Preview(HashSet<Guid> Selection, BillableRequest[] Requests, InvoiceLine[] Lines, InvoiceLine[] Manual, decimal Total, bool MissingPrice);
    private Preview? preview;
    private readonly SnapshotView<(StoreInvoice[] Invoices, BillableRequest[] Requests), (int ToInvoice, int Unpaid, decimal Total)> billingTotals =
        new(static key => (key.Requests.Count(r => r.InvoiceId == null), key.Invoices.Count(i => !i.Paid),
            key.Invoices.Where(i => !i.Paid).Sum(i => (decimal)i.Total)));
    private readonly SnapshotView<InvoiceListing[], Dictionary<Guid, InvoiceListing>> latestListings = new(static listings =>
        listings.Where(l => l.State != "cancelled").GroupBy(l => l.InvoiceId).ToDictionary(g => g.Key, g => g.MaxBy(l => l.CreatedAt)!));
    private readonly SnapshotView<(StoreInvoice[] Items, Dictionary<Guid, InvoiceListing> Listings, string Search, int State), StoreInvoice[]> issuedResults =
        new(static key =>
        {
            var term = key.Search.Trim();
            return key.Items.Where(i => (term.Length == 0 || i.FriendLabel.Contains(term, StringComparison.OrdinalIgnoreCase) || i.Id.ToString().Contains(term, StringComparison.OrdinalIgnoreCase))
                && (key.State == 0 || key.State == 1 && !i.Paid || key.State == 2 && i.Paid || key.State == 3 && key.Listings.GetValueOrDefault(i.Id)?.State == "attention"))
                .OrderByDescending(i => i.CreatedAt).ToArray();
        });
    private sealed record DeliveryGroup(string Key, string Label, int Uninvoiced, BillableRequest[] Requests);
    private readonly SnapshotView<(BillableRequest[] Requests, bool IncludeInvoiced), DeliveryGroup[]> deliveryGroups = new(static key =>
        key.Requests.GroupBy(r => r.ReaderId)
            .Select(g => new DeliveryGroup(g.Key, g.First().FriendLabel, g.Count(r => r.InvoiceId == null),
                g.Where(r => key.IncludeInvoiced || r.InvoiceId == null).OrderByDescending(r => r.EndedAt).ToArray()))
            .Where(g => g.Requests.Length > 0).OrderBy(g => g.Label).ToArray());

    private void DrawPriceToolbar()
    {
        var billing = plugin.Billing; billing.EnsureLoaded();
        ImGui.TextDisabled("Unit prices · gil per item · shared across this store");
        if (billing.Status.Length > 0) ImGui.TextWrapped(billing.Status);
        if (!billing.CanEditPrices) ImGui.TextDisabled("Edit prices on a PC connected with the store owner credential.");
        ImGui.BeginDisabled(billing.Busy || !billing.Current);
        ImGui.BeginDisabled(!billing.PricesDirty);
        if (TraderStyle.PrimaryButton("Save prices")) billing.SavePrices();
        TraderStyle.NextAction("Discard price edits");
        if (TraderStyle.ConfirmButton("DiscardPrices", "Discard price edits", "Discard unsaved prices?", "Reload the store's current prices. Your item and provider selections are kept.", "Discard")) billing.DiscardPrices();
        ImGui.EndDisabled();
        TraderStyle.NextAction("Refresh prices");
        if (TraderStyle.ActionButton("Refresh prices")) billing.Refresh();
        ImGui.EndDisabled();
    }
    private void DrawUnitPrice(uint item, bool hq)
    {
        var billing = plugin.Billing;
        ImGui.BeginDisabled(billing.Busy || !billing.Current || !billing.CanEditPrices);
        var priced = billing.PriceDraft.TryGetValue((item, hq), out var value);
        if (ImGui.Checkbox("Set price", ref priced)) billing.SetPrice(item, hq, priced ? value : null);
        ImGui.SameLine(); ImGui.BeginDisabled(!priced);
        ImGui.SetNextItemWidth(TraderStyle.Px(140));
        if (ImGui.InputInt("gil / unit", ref value, 0, 0)) billing.SetPrice(item, hq, value);
        ImGui.EndDisabled(); ImGui.EndDisabled();
        if (!priced) ImGui.TextDisabled("Unpriced · not free. Enter a price before invoicing.");
        else if (value == 0) ImGui.TextDisabled("Free · 0 gil per item");
    }

    private Guid selectedInvoice;
    private int invoiceStateFilter;
    private int invoiceView;
    private bool invoiceViewInitialized;
    private string deliveryFriend = "";
    private static readonly string[] InvoiceViews = ["Issued invoices", "Create invoice", "Payment setup"];
    private static readonly string[] InvoiceSides = ["Issued by me", "Owed by me"];
    private readonly Dictionary<string, int> requestPages = [];

    private void DrawInvoices()
    {
        var side = plugin.Config.Ui.InvoiceSide;
        if (side < 0) side = plugin.Billing.Access == null ? 1 : 0;
        if (TraderStyle.Tabs("InvoiceSide", InvoiceSides, ref side))
        { plugin.Config.Ui.InvoiceSide = side; plugin.Save(); }
        ImGui.Spacing();
        if (side == 1) DrawOwedInvoices();
        else DrawOwnerInvoices();
    }

    private void DrawOwnerInvoices()
    {
        if (!invoiceViewInitialized) { invoiceView = plugin.Config.Ui.InvoiceView; invoiceViewInitialized = true; }
        var billing = plugin.Billing; billing.EnsureLoaded();
        if (billing.Access == null) { TraderStyle.EmptyState("Connect your store", "An owner or publisher credential is needed to manage invoices."); return; }
        ImGui.BeginDisabled(billing.Busy);
        if (TraderStyle.SecondaryButton(billing.Busy ? "Refreshing…" : "Refresh")) billing.Refresh();
        ImGui.EndDisabled();
        if (billing.Status.Length > 0) { TraderStyle.NextAction(260); ImGui.TextWrapped(billing.Status); }
        if (!billing.Current) { ImGui.TextDisabled("Loading this store's billing records…"); return; }
        if (invoiceView == 0)
        {
            var totals = billingTotals.Get((billing.Invoices, billing.Requests));
            TraderStyle.Metrics("InvoiceTotals",UiIcon.Items,$"{totals.ToInvoice:N0}","Deliveries to invoice",UiIcon.Receipt,$"{totals.Unpaid:N0}","Unpaid invoices",UiIcon.Store,$"{totals.Total:N0}","Gil outstanding");
        }
        ImGui.Spacing();
        if (TraderStyle.Tabs("InvoiceWorkspace", InvoiceViews, ref invoiceView)) { plugin.Config.Ui.InvoiceView = invoiceView; plugin.Save(); }
        if (invoiceView == 0) DrawIssuedInvoices();
        else if (invoiceView == 1) DrawDeliveredRequests();
        else
        {
            DrawMannequinSetup();
            if (ImGui.CollapsingHeader("Sharing & connection details")) ImGui.TextWrapped(billing.SharingStatus);
        }
    }

    private void DrawIssuedInvoices()
    {
        var billing = plugin.Billing;
        if (BeginStoreFilters("IssuedFilters"))
        {
            if (TraderStyle.SearchField("##invoiceFilter", "Find a friend or invoice…", ref invoiceFilter)) invoicePage = 0;
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1);
            if (ImGui.Combo("##InvoiceStatus", ref invoiceStateFilter, "All invoices\0Unpaid\0Paid\0Needs attention\0")) invoicePage = 0;
            TraderStyle.Tooltip("Filter invoice status"); ImGui.EndTable();
        }
        var listings = latestListings.Get(billing.Listings);
        var invoices = issuedResults.Get((billing.Invoices, listings, invoiceFilter, invoiceStateFilter));
        if (invoices.Length == 0) { TraderStyle.EmptyState("No matching invoices", "Use Create invoice to combine delivered requests for a friend, or change the filters."); return; }
        TraderStyle.Pagination("InvoicePages", invoices.Length, 12, ref invoicePage);
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(680);
        if (ImGui.BeginTable("InvoiceList", wide ? 5 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, TraderStyle.ListHeight(selectedInvoice == Guid.Empty ? 48 : 240, 140, 360))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Friend / invoice", ImGuiTableColumnFlags.WidthStretch, 2); ImGui.TableSetupColumn("Total · gil", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            if (wide) { ImGui.TableSetupColumn("Payment"); ImGui.TableSetupColumn("Listing"); ImGui.TableSetupColumn("Issued", ImGuiTableColumnFlags.WidthStretch, 1.5f); }
            ImGui.TableHeadersRow();
            foreach (var invoice in invoices.Skip(invoicePage * 12).Take(12))
            {
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                if (ImGui.Selectable(invoice.FriendLabel + "##" + invoice.Id, selectedInvoice == invoice.Id, ImGuiSelectableFlags.SpanAllColumns)) selectedInvoice = invoice.Id;
                TraderStyle.Tooltip(invoice.FriendLabel + "\nInvoice " + invoice.Id);
                ImGui.TextDisabled(invoice.Id.ToString()[..8]);
                var state = listings.GetValueOrDefault(invoice.Id)?.State;
                if (!wide) ImGui.TextWrapped($"{(invoice.Paid ? "Paid" : "Unpaid")} · {ListingStateLabel(state)} · {invoice.CreatedAt.ToLocalTime():d}");
                ImGui.TableNextColumn(); ImGui.TextColored(TraderStyle.Accent, $"{invoice.Total:N0}");
                if (wide)
                {
                    ImGui.TableNextColumn(); TraderStyle.Badge(invoice.Paid ? "PAID" : "UNPAID", invoice.Paid ? TraderStyle.Success : TraderStyle.Gold);
                    ImGui.TableNextColumn(); ImGui.TextColored(state == "attention" ? TraderStyle.Danger : TraderStyle.Muted, ListingStateLabel(state));
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(invoice.CreatedAt.ToLocalTime().ToString("g"));
                }
            }
            ImGui.EndTable();
        }
        var selected = invoices.FirstOrDefault(i => i.Id == selectedInvoice);
        if (selected == null) { ImGui.TextDisabled("Select an invoice to view items, create its listing or record payment."); return; }
        ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
        ImGui.PushID(selected.Id.ToString());
        if (TraderStyle.SmallAction("Close invoice details")) selectedInvoice = Guid.Empty;
        TraderStyle.Section(selected.FriendLabel, $"Invoice {selected.Id.ToString()[..8]} · {selected.CreatedAt.ToLocalTime():g} · {selected.RequestIds.Length} deliveries");
        DrawInvoiceLines(selected.Lines, "IssuedLines");
        ImGui.TextColored(TraderStyle.Accent, $"Invoice total: {selected.Total:N0} gil");
        ImGui.Spacing();
        if (TraderStyle.SecondaryButton("Copy invoice"))
            ImGui.SetClipboardText($"Invoice {selected.Id}\n{selected.FriendLabel}\n" + string.Join("\n", selected.Lines.Select(l => $"{l.Name}{(l.HighQuality ? " HQ" : "")} × {l.Quantity:N0} @ {l.UnitPrice:N0} gil = {l.Amount:N0} gil")) + $"\nTotal: {selected.Total:N0} gil\nRequests: " + string.Join(", ", selected.RequestIds));
        ImGui.BeginDisabled(billing.Busy);
        if (TraderStyle.ConfirmButton("Paid", selected.Paid ? "Mark unpaid" : "Mark paid", "Update payment status?", $"Invoice for {selected.FriendLabel} · {selected.Total:N0} gil. This only changes your payment record; it does not verify a mannequin purchase.", "Save status")) billing.SetPaid(selected, !selected.Paid);
        ImGui.Spacing(); TraderStyle.Section("Payment listing", "One equipment item at the full invoice price.");
        DrawInvoiceListing(selected);
        ImGui.EndDisabled();
        if (ImGui.CollapsingHeader("Included delivery IDs"))
            foreach (var id in selected.RequestIds) ImGui.TextUnformatted(id.ToString());
        ImGui.PopID();
    }

    private static string ListingStateLabel(string? state) => state switch
    {
        "queued" => "Queued", "active" => "In progress", "attention" => "Needs attention", "created" => "Listed",
        _ => "Not queued",
    };

    private void DrawDeliveredRequests()
    {
        var billing = plugin.Billing;
        if (!ReferenceEquals(lineSource, billing.Requests) || !ReferenceEquals(linePrices, billing.Prices))
        {
            lineSource = billing.Requests;
            linePrices = billing.Prices;
            deliveryLines.Clear();
            preview = null;
        }
        TraderStyle.Section("Create an invoice", "Choose a friend and their completed deliveries.");
        TraderStyle.Toggle("Include already invoiced", ref showInvoiced);
        ImGui.BeginDisabled(billing.Busy);
        var groups = deliveryGroups.Get((billing.Requests, showInvoiced));
        if (groups.Length == 0)
            TraderStyle.EmptyState("No matching deliveries", "Completed requests appear after their delivery receipt is published. Change the filter or include already invoiced requests.");
        else
        {
            if (!groups.Any(g => g.Key == deliveryFriend)) deliveryFriend = groups.Any(g => g.Key == invoiceFriend) ? invoiceFriend : groups[0].Key;
            TraderStyle.FieldLabel("Friend");
            if (ImGui.BeginCombo("##DeliveryFriend", groups.First(g => g.Key == deliveryFriend).Label))
            {
                TraderStyle.SearchField("##DeliveryFriendFilter", "Find a friend…", ref invoiceFilter);
                foreach (var group in groups.Where(g => g.Label.Contains(invoiceFilter.Trim(), StringComparison.OrdinalIgnoreCase)))
                    if (ImGui.Selectable($"{group.Label} · {group.Uninvoiced} to invoice##{group.Key}", deliveryFriend == group.Key)) deliveryFriend = group.Key;
                ImGui.EndCombo();
            }
            var friend = groups.First(g => g.Key == deliveryFriend);
            var requests = friend.Requests;
            ImGui.PushID(friend.Key);
            if (TraderStyle.SmallAction("Select uninvoiced"))
            { invoiceFriend = friend.Key; invoiceSelection.Clear(); foreach (var r in requests.Where(r => r.InvoiceId == null).Take(100)) invoiceSelection.Add(r.Id); reviewedRequests = null; }
            TraderStyle.Tooltip("Selects up to 100 deliveries for this friend. Replaces the previous friend's selection.");
            TraderStyle.NextAction("Clear selection");
            if (TraderStyle.SmallAction("Clear selection")) { invoiceSelection.Clear(); reviewedRequests = null; }
            TraderStyle.NextAction(160); ImGui.TextDisabled($"{invoiceSelection.Count}/100 selected");
            var page = requestPages.GetValueOrDefault(friend.Key);
            TraderStyle.Pagination("DeliveryPages", requests.Length, 20, ref page); requestPages[friend.Key] = page;
            var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(650);
            if (ImGui.BeginTable("DeliveredRequests", wide ? 3 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY,
                    new(0, TraderStyle.ListHeight(invoiceSelection.Count > 0 ? 260 : 64, 140, 360))))
            {
                ImGui.TableSetupScrollFreeze(0, 1); ImGui.TableSetupColumn("Delivery", ImGuiTableColumnFlags.WidthStretch, 2);
                ImGui.TableSetupColumn("Items", ImGuiTableColumnFlags.WidthStretch, 2);
                if (wide) ImGui.TableSetupColumn("Invoice");
                ImGui.TableHeadersRow();
                foreach (var request in requests.Skip(page * 20).Take(20))
                {
                    ImGui.PushID(request.Id.ToString()); ImGui.TableNextRow(); ImGui.TableNextColumn();
                    ImGui.BeginDisabled(request.InvoiceId != null);
                    var chosen = invoiceSelection.Contains(request.Id);
                    if (ImGui.Checkbox($"{request.Recipient.Name}##chosen", ref chosen))
                    {
                        if (invoiceFriend != friend.Key) { invoiceSelection.Clear(); invoiceFriend = friend.Key; }
                        if (chosen && invoiceSelection.Count < 100) invoiceSelection.Add(request.Id); else invoiceSelection.Remove(request.Id);
                        reviewedRequests = null;
                    }
                    ImGui.EndDisabled();
                    ImGui.TextWrapped($"{request.Recipient.World} · {request.EndedAt?.ToLocalTime():g}");
                    if (!wide) ImGui.TextWrapped(request.InvoiceId is { } narrowId ? "Invoice " + narrowId.ToString()[..8] : "Not invoiced");
                    ImGui.TableNextColumn();
                    var delivered = DeliveredLines(request);
                    ImGui.TextWrapped(string.Join(", ", delivered.Take(3).Select(l => $"{l.Name} × {l.Quantity:N0}")));
                    if (delivered.Length > 3) ImGui.TextDisabled($"+{delivered.Length - 3} more items");
                    if (TraderStyle.SmallAction("View items")) ImGui.OpenPopup("DeliveryItems");
                    TraderStyle.DialogSize(540, 350);
                    if (ImGui.BeginPopup("DeliveryItems")) { DrawInvoiceLines(delivered, "DeliveryLines"); ImGui.EndPopup(); }
                    if (wide) { ImGui.TableNextColumn(); ImGui.TextUnformatted(request.InvoiceId is { } id ? id.ToString()[..8] : "Not invoiced"); }
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            ImGui.PopID();
        }
        if (invoiceSelection.Count > 0)
        {
            ImGui.Separator();
            DrawInvoiceReview();
        }
        ImGui.EndDisabled();
    }

    private readonly record struct LineSummary((uint ItemId, bool HighQuality, long UnitPrice, string Name) Key, long Quantity, decimal Amount);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<InvoiceLine[], LineSummary[]> summaries = new();
    private void DrawInvoiceLines(InvoiceLine[] source, string id)
    {
        var lines = summaries.GetValue(source, static values => values.GroupBy(l => (l.ItemId, l.HighQuality, l.UnitPrice, l.Name))
            .Select(group => new LineSummary(group.Key, group.Sum(l => l.Quantity), group.Sum(l => (decimal)l.Amount))).ToArray());
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(550);
        if (!ImGui.BeginTable(id, wide ? 4 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, Math.Min(TraderStyle.Px(220), ImGui.GetTextLineHeightWithSpacing() * (wide ? lines.Length + 2 : lines.Length * 4 + 2))))) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, wide ? 3 : 2); if (wide) { ImGui.TableSetupColumn("Quantity"); ImGui.TableSetupColumn("Unit · gil"); } ImGui.TableSetupColumn("Amount · gil"); ImGui.TableHeadersRow();
        foreach (var line in lines)
        {
            ImGui.TableNextRow(); ImGui.TableNextColumn(); ItemIcons.Draw(line.Key.ItemId, line.Key.HighQuality);
            ImGui.TextWrapped(line.Key.Name + (line.Key.HighQuality ? " · HQ" : ""));
            if (wide) ImGui.TableNextColumn();
            ImGui.TextUnformatted($"× {line.Quantity:N0}");
            if (wide) ImGui.TableNextColumn();
            ImGui.TextUnformatted(line.Key.UnitPrice < 0 ? "Price needed" : $"{line.Key.UnitPrice:N0} / unit");
            ImGui.TableNextColumn();
            ImGui.TextColored(line.Key.UnitPrice < 0 ? TraderStyle.Gold : TraderStyle.Text, line.Key.UnitPrice < 0 ? "—" : $"{line.Amount:N0}");
        }
        ImGui.EndTable();
    }
    private InvoiceLine[] DeliveredLines(BillableRequest request)
    {
        if (deliveryLines.TryGetValue(request, out var lines)) return lines;
        return deliveryLines[request] = ReadDeliveryLines(request).ToArray();
    }
    private IEnumerable<InvoiceLine> ReadDeliveryLines(BillableRequest request)
    {
        var receipt = ReadReceipt(request.Receipt);
        foreach (var item in receipt?.Items ?? [])
        {
            if (item.Delivered == 0) continue;
            var stock = request.Items.FirstOrDefault(i => i.ItemId == item.ItemId && i.HighQuality == item.HighQuality);
            var saved = request.Prices.FirstOrDefault(p => p.ItemId == item.ItemId && p.HighQuality == item.HighQuality);
            long price = saved?.UnitPrice ?? legacyPrices.GetValueOrDefault((item.ItemId, item.HighQuality), plugin.Billing.Prices?.Items.FirstOrDefault(p => p.ItemId == item.ItemId && p.HighQuality == item.HighQuality) is { } current ? checked((int)current.UnitPrice) : -1);
            yield return new(request.Id, item.ItemId, item.HighQuality, stock?.Name ?? $"Item {item.ItemId}", checked((long)item.Delivered), price, price < 0 ? 0 : checked((long)item.Delivered * price), saved == null);
        }
    }
    private void DrawInvoiceReview()
    {
        var billing = plugin.Billing;
        if (preview == null || !preview.Selection.SetEquals(invoiceSelection))
        {
            var chosen = billing.Requests.Where(r => invoiceSelection.Contains(r.Id) && r.InvoiceId == null).ToArray();
            var items = chosen.SelectMany(DeliveredLines).ToArray();
            preview = new([.. invoiceSelection], chosen, items, items.Where(l => l.ManualPrice).DistinctBy(l => (l.ItemId, l.HighQuality)).ToArray(),
                items.Sum(l => (decimal)l.Amount), items.Any(l => l.UnitPrice < 0));
        }
        var current = preview;
        var requests = current.Requests;
        var lines = current.Lines;
        TraderStyle.Section("Selected for " + requests.FirstOrDefault()?.FriendLabel);
        TraderStyle.Section($"Invoice preview · {requests.Length} requests");
        DrawInvoiceLines(lines, "InvoicePreviewLines");
        foreach (var item in current.Manual)
        {
            ImGui.PushID($"legacy{item.ItemId}{item.HighQuality}");
            ImGui.TextWrapped($"Price for older/unpriced deliveries: {item.Name}{(item.HighQuality ? " HQ" : "")}");
            var price = Math.Max(0, checked((int)item.UnitPrice));
            ImGui.SetNextItemWidth(TraderStyle.Px(160));
            if (ImGui.InputInt("gil per unit", ref price, 0, 0) || item.UnitPrice < 0 && TraderStyle.SmallAction("Use 0 gil (free)"))
            {
                legacyPrices[(item.ItemId, item.HighQuality)] = Math.Clamp(price, 0, InvoicePricing.MaximumUnitPrice);
                reviewedRequests = null;
                deliveryLines.Clear();
                preview = null;
            }
            ImGui.PopID();
        }
        ImGui.TextColored(TraderStyle.Accent, $"Total: {current.Total:N0} gil");
        TraderStyle.HelpText("How totals are calculated", "Only confirmed delivered quantities are charged. Prices captured with requests take priority. Explicit prices above apply only to older, unpriced deliveries.");
        ImGui.BeginDisabled(preview == null || requests.Length == 0 || lines.Length == 0 || current.MissingPrice || current.Total > 9_007_199_254_740_991m);
        if (TraderStyle.PrimaryButton("Create invoice"))
        {
            var ids = requests.Select(r => r.Id).Order().ToArray(); var prices = current.Manual.Select(l => new ItemPrice(l.ItemId, l.HighQuality, l.UnitPrice)).OrderBy(p => p.ItemId).ThenBy(p => p.HighQuality).ToArray();
            if (reviewedRequests == null || !ids.SequenceEqual(reviewedRequests) || !prices.SequenceEqual(reviewedPrices)) draftInvoiceId = Guid.NewGuid();
            reviewedRequests = ids; reviewedPrices = prices;
            billing.CreateInvoice(draftInvoiceId, ids, prices);
        }
        ImGui.EndDisabled();
    }
}
