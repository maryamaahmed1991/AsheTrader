namespace AsheTrader.Core.Tests;

public sealed class TradeSettlementEvidenceTests
{
    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, true)]
    [InlineData(true, true, true, true)]
    public void ClosedTradeRequiresOurAcceptanceOrConfirmation(bool receiver, bool accepted, bool confirmed, bool expected) =>
        Assert.Equal(expected, TradeSettlementEvidence.CanVerify(receiver, accepted, confirmed));

    [Theory]
    [InlineData(true, 5, 5000, true)]
    [InlineData(false, 5000, 5, true)]
    [InlineData(true, 5, 5, false)] // Cancellation: no received inventory.
    [InlineData(true, 5, 4999, false)]
    [InlineData(true, 5, 5001, false)]
    [InlineData(false, 5000, 5000, false)]
    [InlineData(true, 5000, 5, false)]
    public void OnlyExactDirectionalDeltasCanComplete(bool receiver, ulong before, ulong after, bool expected)
    {
        var item = new ItemKey(5261, false);
        Assert.Equal(expected, TradeSettlementEvidence.InventoryMatches(receiver,
            new Dictionary<ItemKey, ulong> { [item] = before },
            new Dictionary<ItemKey, ulong> { [item] = after },
            new Dictionary<ItemKey, ulong> { [item] = 4995 }));
    }

    [Fact]
    public void ChangedQualityOrUnrelatedInventoryCannotBeCountedAsSuccess()
    {
        var item = new ItemKey(5261, false);
        var hq = new ItemKey(5261, true);
        var other = new ItemKey(10155, false);
        var expected = new Dictionary<ItemKey, ulong> { [item] = 999 };
        Assert.False(TradeSettlementEvidence.InventoryMatches(true, new Dictionary<ItemKey, ulong>(),
            new Dictionary<ItemKey, ulong> { [hq] = 999 }, expected));
        Assert.False(TradeSettlementEvidence.InventoryMatches(true, new Dictionary<ItemKey, ulong> { [other] = 1 },
            new Dictionary<ItemKey, ulong> { [item] = 999 }, expected));
        Assert.False(TradeSettlementEvidence.InventoryMatches(true, new Dictionary<ItemKey, ulong>(),
            new Dictionary<ItemKey, ulong>(), new Dictionary<ItemKey, ulong>()));
    }
}
