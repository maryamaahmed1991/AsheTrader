using AsheTrader.Core.Store;

namespace AsheTrader.Core.Tests.Store;

public class SupplyStockPolicyTests
{
    [Theory]
    [InlineData(0UL, 0UL, 0UL)]
    [InlineData(5000UL, 0UL, 5000UL)]
    [InlineData(5000UL, 1000UL, 4000UL)]
    [InlineData(1000UL, 1000UL, 0UL)]
    [InlineData(999UL, 1000UL, 0UL)]
    [InlineData(5000UL, ulong.MaxValue, 0UL)]
    [InlineData(ulong.MaxValue, ulong.MaxValue, 0UL)]
    [InlineData(ulong.MaxValue, ulong.MaxValue - 3, 3UL)]
    [InlineData(1_500_000_000UL, 600_000_000UL, 900_000_000UL)]
    [InlineData(ulong.MaxValue, 0UL, 1_000_000_000UL)]
    public void PublicationExcludesHoldBeforeApplyingServiceQuantityLimit(ulong total, ulong hold, ulong expected)
        => Assert.Equal(expected, SupplyStockPolicy.PublishableQuantity(total, hold));

    [Fact]
    public void OutstandingRequestsSubtractFromSurplusWithoutSubtractingHoldTwice()
    {
        var published = SupplyStockPolicy.PublishableQuantity(5000, 1000);
        var snapshot = SupplyStockSnapshot.Create(new(1, 1, "Supply", Guid.NewGuid(), "[]",
            [new(10155, false, published, 700)]), DateTimeOffset.UtcNow);
        Assert.Equal(4000UL, snapshot.Rows[(10155, false)].Published);
        Assert.Equal(3300UL, snapshot.Rows[(10155, false)].Available);
    }
}
