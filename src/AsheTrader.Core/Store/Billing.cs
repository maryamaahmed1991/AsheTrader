namespace AsheTrader.Core.Store;

public sealed record ItemPrice(uint ItemId, bool HighQuality, long UnitPrice);
public sealed record PriceBook(long Revision, ItemPrice[] Items);
public sealed record BillingPage<T>(T[] Items, string? Next);
public sealed record BillableRequest(Guid Id, string ReaderId, string FriendLabel, string SourceId,
    FriendRecipient Recipient, DateTimeOffset CreatedAt, DateTimeOffset? EndedAt, StoreStockItem[] Items,
    ItemPrice[] Prices, string Receipt, Guid? InvoiceId);
public sealed record InvoiceLine(Guid RequestId, uint ItemId, bool HighQuality, string Name,
    long Quantity, long UnitPrice, long Amount, bool ManualPrice);
public sealed record StoreInvoice(Guid Id, string ReaderId, string FriendLabel, DateTimeOffset CreatedAt,
    InvoiceLine[] Lines, long Total, Guid[] RequestIds, bool Paid, DateTimeOffset? PaidAt, long Revision, string Note);
public sealed record ListingProfile(Guid Id, Guid PeerId, string Label, string CharacterId, string CharacterName,
    string World, string HouseAddress, string RetainerName, uint ItemId, bool HighQuality, float[] Position,
    uint DataId, uint TerritoryId, string? SourceId = null, string? PaymentPatterns = null);
public sealed record InvoiceListing(Guid Id, Guid InvoiceId, Guid ProfileId, string SourceId, ListingProfile Profile,
    long Amount, string State, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string Detail);
public sealed record ListingProfileSaveResult(bool Ok, Guid Id, bool Updated);

public static class InvoicePricing
{
    public const int MaximumUnitPrice = 999_999_999;
    public static long? Quote(IEnumerable<StoreStockItem> items, IEnumerable<ItemPrice> prices)
    {
        var book = prices.ToDictionary(x => (x.ItemId, x.HighQuality));
        decimal sum = 0;
        foreach (var item in items)
        {
            if (!book.TryGetValue((item.ItemId, item.HighQuality), out var price)) return null;
            if (price.UnitPrice is < 0 or > MaximumUnitPrice) return null;
            sum += (decimal)item.Quantity * price.UnitPrice;
            if (sum > 9_007_199_254_740_991m) return null;
        }
        return (long)sum;
    }
}
