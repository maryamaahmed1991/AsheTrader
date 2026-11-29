using AsheTrader.Core.Store;
using AsheTrader.Workflow;
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;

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

    private void DrawPriceToolbar()
    {
        var billing = plugin.Billing; billing.EnsureLoaded();
        ImGui.TextDisabled("Unit prices · gil per item · shared across this store");
        if (billing.Status.Length > 0) ImGui.TextWrapped(billing.Status);
        if (!billing.CanEditPrices) ImGui.TextDisabled("Edit prices on a PC connected with the store owner credential.");
        ImGui.BeginDisabled(billing.Busy || !billing.Current);
        ImGui.BeginDisabled(!billing.PricesDirty);
        if (TraderStyle.PrimaryButton("Save prices")) billing.SavePrices();
        ImGui.SameLine();
        if (TraderStyle.ConfirmButton("DiscardPrices", "Discard price edits", "Discard unsaved prices?", "Reload the store's current prices. Your item and provider selections are kept.", "Discard")) billing.DiscardPrices();
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Refresh prices")) billing.Refresh();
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

    private void DrawInvoices()
    {
        var billing = plugin.Billing; billing.EnsureLoaded();
        TraderStyle.Section("Invoices", "Combine completed deliveries for one friend. Only confirmed delivered items are charged.");
        if (billing.Access == null) { TraderStyle.EmptyState("Connect your store", "An owner or publisher credential is needed to manage invoices."); return; }
        ImGui.BeginDisabled(billing.Busy);
        if (ImGui.Button("Refresh deliveries & invoices")) billing.Refresh();
        ImGui.EndDisabled();
        ImGui.TextWrapped(billing.Status);
        ImGui.TextDisabled(billing.SharingStatus);
        if (!billing.Current) return;
        DrawMannequinSetup();
        TraderStyle.SearchField("##invoiceFilter", "Find a friend or invoice…", ref invoiceFilter);
        ImGui.BeginDisabled(billing.Busy);
        if (ImGui.CollapsingHeader("Delivered requests###InvoiceRequests", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Checkbox("Include already invoiced", ref showInvoiced);
            foreach (var friend in billing.Requests.GroupBy(r => r.ReaderId).Where(g => string.IsNullOrWhiteSpace(invoiceFilter) || g.First().FriendLabel.Contains(invoiceFilter.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                var requests = friend.Where(r => showInvoiced || r.InvoiceId == null).OrderByDescending(r => r.EndedAt).ToArray();
                if (requests.Length == 0) continue;
                ImGui.PushID(friend.Key);
                if (ImGui.CollapsingHeader($"{friend.First().FriendLabel} · {requests.Count(r => r.InvoiceId == null)} uninvoiced###FriendInvoices"))
                {
                    if (ImGui.SmallButton("Select all uninvoiced"))
                    { invoiceFriend = friend.Key; invoiceSelection.Clear(); foreach (var r in requests.Where(r => r.InvoiceId == null).Take(100)) invoiceSelection.Add(r.Id); reviewedRequests = null; }
                    ImGui.SameLine(); if (ImGui.SmallButton("Select none")) { invoiceSelection.Clear(); reviewedRequests = null; }
                    foreach (var request in requests)
                    {
                        ImGui.PushID(request.Id.ToString());
                        ImGui.BeginDisabled(request.InvoiceId != null);
                        var selected = invoiceSelection.Contains(request.Id);
                        if (ImGui.Checkbox($"{request.EndedAt?.ToLocalTime():g} · {request.Recipient.Name}@{request.Recipient.World}", ref selected))
                        {
                            if (invoiceFriend != friend.Key) { invoiceSelection.Clear(); invoiceFriend = friend.Key; }
                            if (selected && invoiceSelection.Count < 100) invoiceSelection.Add(request.Id); else invoiceSelection.Remove(request.Id);
                            reviewedRequests = null;
                        }
                        ImGui.EndDisabled();
                        if (request.InvoiceId is { } invoice) ImGui.TextDisabled($"Invoiced · {invoice.ToString()[..8]}");
                        if (ImGui.TreeNode("Delivered items"))
                        { foreach (var line in DeliveredLines(request)) ImGui.TextWrapped($"{line.Name}{(line.HighQuality ? " HQ" : "")} × {line.Quantity:N0} · {(line.UnitPrice < 0 ? "price needed" : $"{line.UnitPrice:N0} gil each")}"); ImGui.TreePop(); }
                        ImGui.PopID();
                    }
                }
                ImGui.PopID();
            }
            if (billing.Requests.Length == 0) TraderStyle.EmptyState("No completed deliveries", "Requests appear here once the supplying PC has published the final delivery receipt.");
            if (invoiceSelection.Count > 0) DrawInvoiceReview();
        }
        ImGui.Separator();
        TraderStyle.Section("Issued invoices", "Payment is marked manually. Creating a mannequin listing does not mark an invoice paid.");
        var invoices = billing.Invoices.Where(i => string.IsNullOrWhiteSpace(invoiceFilter) || i.FriendLabel.Contains(invoiceFilter.Trim(), StringComparison.OrdinalIgnoreCase) || i.Id.ToString().Contains(invoiceFilter.Trim(), StringComparison.OrdinalIgnoreCase)).OrderByDescending(i => i.CreatedAt).ToArray();
        TraderStyle.Pagination("InvoicePages", invoices.Length, 30, ref invoicePage);
        foreach (var invoice in invoices.Skip(invoicePage * 30).Take(30))
        {
            ImGui.PushID(invoice.Id.ToString());
            if (ImGui.CollapsingHeader($"{invoice.FriendLabel} · {invoice.Total:N0} gil · {(invoice.Paid ? "PAID" : "UNPAID")} · {invoice.CreatedAt.ToLocalTime():g}##Invoice"))
            {
                ImGui.TextDisabled($"Invoice {invoice.Id} · {invoice.RequestIds.Length} request(s)");
                foreach (var lines in invoice.Lines.GroupBy(l => (l.ItemId, l.HighQuality, l.UnitPrice, l.Name)))
                    ImGui.TextWrapped($"{lines.Key.Name}{(lines.Key.HighQuality ? " HQ" : "")} × {lines.Sum(l => l.Quantity):N0} · {lines.Key.UnitPrice:N0} gil each = {lines.Sum(l => (decimal)l.Amount):N0} gil");
                DrawInvoiceListing(invoice);
                if (ImGui.TreeNode("Included requests")) { foreach (var id in invoice.RequestIds) ImGui.TextUnformatted(id.ToString()); ImGui.TreePop(); }
                if (ImGui.Button("Copy invoice")) ImGui.SetClipboardText($"Invoice {invoice.Id}\n{invoice.FriendLabel}\n" + string.Join("\n", invoice.Lines.Select(l => $"{l.Name}{(l.HighQuality ? " HQ" : "")} x {l.Quantity:N0} @ {l.UnitPrice:N0} gil = {l.Amount:N0} gil")) + $"\nTotal: {invoice.Total:N0} gil\nRequests: " + string.Join(", ", invoice.RequestIds));
                ImGui.SameLine();
                if (TraderStyle.ConfirmButton("Paid", invoice.Paid ? "Mark unpaid" : "Mark paid", "Update payment status?", "This is your manual record. The plugin does not track mannequin purchases.", "Save status")) billing.SetPaid(invoice, !invoice.Paid);
            }
            ImGui.PopID();
        }
        ImGui.EndDisabled();
    }
    private IEnumerable<InvoiceLine> DeliveredLines(BillableRequest request)
    {
        TradeReceipt? receipt;
        try { if (!receiptCache.TryGetValue(request.Receipt, out receipt)) receiptCache[request.Receipt] = receipt = JsonConvert.DeserializeObject<TradeReceipt>(request.Receipt); } catch { yield break; }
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
        var requests = billing.Requests.Where(r => invoiceSelection.Contains(r.Id) && r.InvoiceId == null).ToArray();
        var lines = requests.SelectMany(DeliveredLines).ToArray();
        TraderStyle.Section($"Invoice preview · {requests.Length} requests");
        foreach (var item in lines.GroupBy(l => (l.ItemId, l.HighQuality, l.UnitPrice, l.Name)))
            ImGui.TextWrapped($"{item.Key.Name}{(item.Key.HighQuality ? " HQ" : "")} × {item.Sum(l => l.Quantity):N0} · {(item.Key.UnitPrice < 0 ? "needs a unit price" : $"{item.Sum(l => (decimal)l.Amount):N0} gil")}");
        foreach (var item in lines.Where(l => l.ManualPrice).DistinctBy(l => (l.ItemId, l.HighQuality)))
        {
            ImGui.PushID($"legacy{item.ItemId}{item.HighQuality}");
            ImGui.TextWrapped($"Price for older/unpriced deliveries: {item.Name}{(item.HighQuality ? " HQ" : "")}");
            var price = Math.Max(0, checked((int)item.UnitPrice));
            ImGui.SetNextItemWidth(TraderStyle.Px(160));
            if (ImGui.InputInt("gil per unit", ref price, 0, 0)) { legacyPrices[(item.ItemId, item.HighQuality)] = Math.Clamp(price, 0, InvoicePricing.MaximumUnitPrice); reviewedRequests = null; }
            if (item.UnitPrice < 0 && ImGui.SmallButton("Use 0 gil (free)")) { legacyPrices[(item.ItemId, item.HighQuality)] = 0; reviewedRequests = null; }
            ImGui.PopID();
        }
        ImGui.TextColored(TraderStyle.Accent, $"Total: {lines.Sum(l => (decimal)l.Amount):N0} gil");
        ImGui.TextDisabled("Prices captured with requests take priority. Explicit prices above apply only to older, unpriced deliveries.");
        ImGui.BeginDisabled(requests.Length == 0 || lines.Length == 0 || lines.Any(l => l.UnitPrice < 0) || lines.Sum(l => (decimal)l.Amount) > 9_007_199_254_740_991m);
        if (TraderStyle.PrimaryButton("Create invoice"))
        {
            var ids = requests.Select(r => r.Id).Order().ToArray(); var prices = lines.Where(l => l.ManualPrice).DistinctBy(l => (l.ItemId, l.HighQuality)).Select(l => new ItemPrice(l.ItemId, l.HighQuality, l.UnitPrice)).OrderBy(p => p.ItemId).ThenBy(p => p.HighQuality).ToArray();
            if (reviewedRequests == null || !ids.SequenceEqual(reviewedRequests) || !prices.SequenceEqual(reviewedPrices)) draftInvoiceId = Guid.NewGuid();
            reviewedRequests = ids; reviewedPrices = prices;
            billing.CreateInvoice(draftInvoiceId, ids, prices);
        }
        ImGui.EndDisabled();
    }
}
