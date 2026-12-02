using AsheTrader.Core.Store;
namespace AsheTrader.Core.Tests.Store;
public class SupplyStockSnapshotTests
{
    [Fact]
    public void ServerSnapshotSeparatesQualitiesAndClampsOverReservedStock()
    {
        var offer = new FriendOfferState(1, 1, "Stock", Guid.NewGuid(), "[]",
            [new(10155, false, 1000, 500), new(10155, true, 100, 110)]);
        var snapshot = SupplyStockSnapshot.Create(offer, DateTimeOffset.UtcNow);
        Assert.Equal(500UL, snapshot.Rows[(10155, false)].Available);
        Assert.Equal(0UL, snapshot.Rows[(10155, true)].Available);
        Assert.False(snapshot.Rows.ContainsKey((999, false)));
        Assert.True(snapshot.Enabled);
    }
    [Fact]
    public void OlderServiceCannotMasqueradeAsZeroReservations()
    {
        Assert.Throws<InvalidOperationException>(() => SupplyStockSnapshot.Create(new(1, 1, "Stock", Guid.NewGuid(), "[]"), DateTimeOffset.UtcNow));
        Assert.Throws<InvalidOperationException>(() => SupplyStockSnapshot.Create(null, DateTimeOffset.UtcNow));
        var empty = SupplyStockSnapshot.Create(new(0, 0, "", Guid.Empty, "[]", []), DateTimeOffset.UtcNow);
        Assert.Empty(empty.Rows); Assert.False(empty.Enabled);
    }
}
