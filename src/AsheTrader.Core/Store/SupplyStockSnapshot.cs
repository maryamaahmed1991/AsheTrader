namespace AsheTrader.Core.Store;

/// <summary>Display-only hosted counts; never used to authorize or plan a transfer.</summary>
public sealed record SupplyStockRow(ulong Published, ulong Reserved)
{
    public ulong Available => Published > Reserved ? Published - Reserved : 0;
}

public sealed record SupplyStockSnapshot(IReadOnlyDictionary<(uint Item, bool Hq), SupplyStockRow> Rows,
    bool Enabled, DateTimeOffset RetrievedAt)
{
    public static SupplyStockSnapshot Create(FriendOfferState? offer, DateTimeOffset retrievedAt)
    {
        if (offer?.Stock == null) throw new InvalidOperationException("Update the store service to load reservation-aware counts.");
        return new(offer.Stock.ToDictionary(i => (i.ItemId, i.HighQuality),
            i => new SupplyStockRow(i.Published, i.Reserved)), offer.Enabled == 1, retrievedAt);
    }
}
