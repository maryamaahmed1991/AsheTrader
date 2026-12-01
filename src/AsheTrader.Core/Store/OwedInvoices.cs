namespace AsheTrader.Core.Store;

public sealed record PaymentItem(uint ItemId, bool HighQuality, string? Name);
public sealed record InvoicePayment(string State, DateTimeOffset UpdatedAt, string Seller, string World,
    string HouseAddress, string Mannequin, string Retainer, PaymentItem? Item);
public sealed record OwedInvoice(Guid Id, DateTimeOffset CreatedAt, InvoiceLine[] Lines, long Total,
    Guid[] RequestIds, bool Paid, DateTimeOffset? PaidAt, InvoicePayment? Payment)
{
    public bool CanTravel => !Paid && Total > 0 && Payment is { State: "created" } p && FuelHouseAddress.TryParse(p.HouseAddress, out _);
    public string PaymentStatus => Paid ? "Paid" : Total == 0 ? "No payment due" : Payment?.State switch
    {
        "created" => "Ready to pay", "queued" or "active" => "Preparing payment", "attention" => "Awaiting store owner", _ => "Awaiting payment listing",
    };
}
public sealed record OwedInvoicePage(string StoreName, OwedInvoice[] Items, string? Next);

public static class OwedInvoiceReader
{
    public static async Task<OwedInvoicePage> Read(StoreApi api, StoreAccess access, CancellationToken ct)
    {
        if (access.Role != "reader") throw new InvalidOperationException("Choose a friend invitation to view invoices owed.");
        var items = new Dictionary<Guid, OwedInvoice>();
        var cursors = new HashSet<string>();
        string? next = null;
        string name;
        do
        {
            var page = await api.Send<OwedInvoicePage>(access, HttpMethod.Get,
                "v1/billing/owed" + (next == null ? "" : "?before=" + Uri.EscapeDataString(next)), null, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(page.StoreName) || page.Items == null || page.Items.Length > 100
                || page.Items.Any(i => i == null || i.Id == Guid.Empty || i.Total < 0 || i.Total > 9_007_199_254_740_991L
                    || i.Lines == null || i.RequestIds == null || i.Lines.Any(l => l == null || string.IsNullOrWhiteSpace(l.Name)
                        || l.Quantity < 0 || l.UnitPrice < 0 || l.Amount < 0)))
                throw new InvalidDataException("The store returned an invalid invoice response.");
            name = page.StoreName;
            foreach (var invoice in page.Items) items[invoice.Id] = invoice;
            next = page.Next;
            if (next != null && (!Guid.TryParseExact(next, "D", out _) || !cursors.Add(next) || cursors.Count > 1000))
                throw new InvalidDataException("Invoice pagination could not be completed. Refresh to try again.");
        } while (next != null);
        return new(name, items.Values.OrderByDescending(i => i.CreatedAt).ToArray(), null);
    }
}
