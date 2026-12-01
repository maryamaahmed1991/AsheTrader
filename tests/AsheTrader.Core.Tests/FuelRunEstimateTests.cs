namespace AsheTrader.Core.Tests;

public sealed class FuelRunEstimateTests
{
    private static CharacterProfile Character(ulong id, ulong fc = 1, uint? credits = 100_000) => new()
        { ContentId = id, FreeCompanyId = fc, FreeCompanyCredits = credits, World = "Faerie" };
    private static FuelQueueEntry Buyer(CharacterProfile c) => new()
        { CharacterId = c.ContentId, CompanyKey = FuelQueuePlanner.CompanyKey(c), ExhaustCredits = true, DepositToRetainers = true };

    [Fact]
    public void SharedCompanyBudgetIsConsumedOnceAcrossBuyers()
    {
        var a = Character(1); var b = Character(2);
        var estimate = FuelRunEstimator.Calculate([Buyer(a), Buyer(b)], [a, b], new Dictionary<ulong, FuelStorageEstimate>
            { [1] = new(0, 100, 200), [2] = new(0, 100, 900) });
        Assert.Equal(1000UL, estimate.Purchase);
        Assert.Equal(1000UL, estimate.CreditMaximum);
        Assert.Equal(1300UL, estimate.StorageMaximum);
    }

    [Fact]
    public void ReservesTargetsAndDepositSettingLimitEstimate()
    {
        var a = Character(1); var b = Character(2, 2);
        var first = Buyer(a); first.CreditReserve = 50_000; first.DepositToRetainers = false;
        var second = Buyer(b); second.ExhaustCredits = false; second.TargetQuantity = 800; second.BuyBelow = 500;
        var estimate = FuelRunEstimator.Calculate([first, second], [a, b], new Dictionary<ulong, FuelStorageEstimate>
            { [1] = new(0, 400, 2000), [2] = new(300, 100, 900) });
        Assert.Equal(900UL, estimate.Purchase);
        Assert.Equal(1500UL, estimate.CreditMaximum);
    }

    [Fact]
    public void NewestFcSnapshotWinsAndAlreadySatisfiedBuyerBuysNothing()
    {
        var a = Character(1); var b = Character(2, credits: 20_000);
        a.FreeCompanyCreditsObservedAt = DateTimeOffset.UnixEpoch;
        b.FreeCompanyCreditsObservedAt = DateTimeOffset.UnixEpoch.AddHours(1);
        var buyer = Buyer(a); buyer.ExhaustCredits = false; buyer.TargetQuantity = 1000; buyer.BuyBelow = 500;
        var estimate = FuelRunEstimator.Calculate([buyer], [a, b], new Dictionary<ulong, FuelStorageEstimate> { [1] = new(600, 100, 100) });
        Assert.Equal(0UL, estimate.Purchase);
        Assert.Equal(200UL, estimate.CreditMaximum);
    }

    [Fact]
    public void MissingStorageDoesNotDoubleSpendRemainingKnownBuyers()
    {
        var a = Character(1); var b = Character(2);
        var estimate = FuelRunEstimator.Calculate([Buyer(a), Buyer(b)], [a, b], new Dictionary<ulong, FuelStorageEstimate> { [2] = new(0, 1000, 1000) });
        Assert.Null(estimate.Purchase);
        Assert.Null(estimate.StorageMaximum);
        Assert.Equal(1000UL, estimate.CreditMaximum);
        Assert.Equal(1, estimate.MissingStorageBuyers);
    }

    [Fact]
    public void MissingCreditsAreUnknownAndSkippedBuyersExcluded()
    {
        var a = Character(1, credits: null); var b = Character(2, 2);
        var skipped = Buyer(b); skipped.Status = FuelQueueEntryStatus.Skipped;
        var estimate = FuelRunEstimator.Calculate([Buyer(a), skipped], [a, b], new Dictionary<ulong, FuelStorageEstimate> { [1] = new(0, 1000, 0) });
        Assert.Null(estimate.Purchase);
        Assert.Null(estimate.CreditMaximum);
        Assert.Equal(1, estimate.MissingCreditCompanies);
        Assert.Equal(0, estimate.MissingStorageBuyers);
    }

    [Fact]
    public void ZeroCreditsAndEmptySelectionRemainZeroEvenWithoutInventory()
    {
        var a = Character(1, credits: 0);
        var estimate = FuelRunEstimator.Calculate([Buyer(a)], [a], new Dictionary<ulong, FuelStorageEstimate>());
        Assert.Equal(0UL, estimate.Purchase);
        Assert.Equal(0UL, estimate.CreditMaximum);
        Assert.Equal(0UL, FuelRunEstimator.Calculate([], [], new Dictionary<ulong, FuelStorageEstimate>()).Purchase);
    }
}
