using System.Text.Json;
using AsheTrader.Core.Jobs;
using static AsheTrader.Core.Tests.Jobs.JobPlannerTests;

namespace AsheTrader.Core.Tests.Jobs;

public sealed class SourceHoldTests
{
    [Theory]
    [InlineData(0UL, 100UL, 0UL)]
    [InlineData(25UL, 75UL, 25UL)]
    [InlineData(100UL, 0UL, 100UL)]
    [InlineData(150UL, 0UL, 100UL)]
    [InlineData(ulong.MaxValue, 0UL, 100UL)]
    public void OnlySurplusAboveHoldFundsDelivery(ulong hold, ulong allocated, ulong held)
    {
        var job = Job([1], (2, 100));
        job.SourceHoldQuantity = hold;
        job.QuantityMode = JobQuantityMode.DeliverAmount;
        var plan = JobPlanner.Plan(job, [Character(1, PeerA, 30, 70), Character(2, PeerB)]);

        Assert.Equal(allocated, plan.AllocatedQuantity);
        Assert.Equal(allocated, plan.SourceBudgets[1]);
        Assert.Equal(held, plan.ProtectedStock.GetValueOrDefault(1UL));
        Assert.Equal(100UL, plan.Definition.Recipients[0].Quantity);
        if (allocated < 100) Assert.Equal(100 - allocated, Assert.Single(plan.UnmetTargets).Missing);
        else Assert.Empty(plan.UnmetTargets);
        _ = TransferJobLedger.Create(plan); // The fixed budget remains a valid executable journal.
    }

    [Fact]
    public void HoldIsAggregatedOnceAndSmallProvidersAreLeftUntouched()
    {
        var job = Job([3, 2, 1], (4, null));
        job.SourceHoldQuantity = 50;
        var plan = JobPlanner.Plan(job, [Character(1, PeerA, 20), Character(2, PeerA, 20), Character(3, PeerA, 160), Character(4, PeerB)]);

        Assert.Equal(150UL, plan.AllocatedQuantity);
        Assert.Equal(20UL, plan.ProtectedStock[1]);
        Assert.Equal(20UL, plan.ProtectedStock[2]);
        Assert.Equal(10UL, plan.ProtectedStock[3]);
        Assert.Equal(0UL, plan.SourceBudgets[1]);
        Assert.Equal(0UL, plan.SourceBudgets[2]);
        Assert.Equal(3UL, Assert.Single(plan.Allocations).SourceCharacterId);

        job.Sources.Reverse();
        var reordered = JobPlanner.Plan(job, [Character(1, PeerA, 20), Character(2, PeerA, 20), Character(3, PeerA, 160), Character(4, PeerB)]);
        Assert.Equal(plan.ProtectedStock.OrderBy(p => p.Key), reordered.ProtectedStock.OrderBy(p => p.Key));
        Assert.Equal(plan.SourceBudgets.OrderBy(p => p.Key), reordered.SourceBudgets.OrderBy(p => p.Key));
    }

    [Fact]
    public void ExistingSourceRecipientProtectionCountsTowardAggregateHold()
    {
        var job = Job([1, 2], (2, 100), (3, 200));
        job.QuantityMode = JobQuantityMode.RestockToTotal;
        job.SourceHoldQuantity = 150;
        var plan = JobPlanner.Plan(job, [Character(1, PeerA, 200), Character(2, PeerA, 120), Character(3, PeerB)]);

        Assert.Equal(120UL, plan.ProtectedStock[2]); // The first 100 were already protected by its target.
        Assert.Equal(30UL, plan.ProtectedStock[1]);
        Assert.Equal(170UL, plan.AllocatedQuantity);
        Assert.Equal(30UL, Assert.Single(plan.UnmetTargets).Missing);
        Assert.All(plan.Allocations, allocation => Assert.Equal(3UL, allocation.RecipientCharacterId));
        _ = TransferJobLedger.Create(plan);
    }

    [Fact]
    public void LargerRecipientProtectionIsNotReducedAndOtherRecipientsDoNotFundHold()
    {
        var job = Job([1, 2], (2, 100), (3, 500));
        job.SourceHoldQuantity = 50;
        var plan = JobPlanner.Plan(job, [Character(1, PeerB, 200), Character(2, PeerA, 120), Character(3, PeerA, 999)]);
        Assert.Equal(120UL, plan.ProtectedStock[2]);
        Assert.Equal(200UL, plan.SourceBudgets[1]);
        Assert.False(plan.ProtectedStock.ContainsKey(1));

        var separate = Job([1], (3, 200));
        separate.SourceHoldQuantity = 50;
        var separatePlan = JobPlanner.Plan(separate, [Character(1, PeerB, 200), Character(3, PeerA, 999)]);
        Assert.Equal(50UL, separatePlan.ProtectedStock[1]);
        Assert.Equal(150UL, separatePlan.AllocatedQuantity);
    }

    [Fact]
    public void CachedHoldBudgetSurvivesPreviewAndDefinitionCopiesWithoutMutatingStock()
    {
        var job = Job([1], (2, 100));
        job.SourceHoldQuantity = 40;
        job.HighQuality = true;
        var source = Character(1, PeerA, 15, 85);
        source.Verification = InventoryVerification.Cached;
        source.RetainerRosterVerified = false;
        source.HasCompleteCachedInventory = true;
        source.Retainers[0].Verification = InventoryVerification.Cached;
        var snapshots = new[] { source, Character(2, PeerB) };

        var preview = JobPlanner.PreviewFunding(job, snapshots);
        var visits = JobPlanner.PlanForVisits(job, snapshots);
        Assert.True(visits.PlannedFromCache);
        Assert.Equal(60UL, preview.AllocatedQuantity);
        Assert.Equal(preview.AllocatedQuantity, visits.AllocatedQuantity);
        Assert.Equal(40UL, preview.Definition.SourceHoldQuantity);
        Assert.True(preview.Definition.HighQuality);
        job.SourceHoldQuantity = 99;
        Assert.Equal(40UL, visits.Definition.SourceHoldQuantity);
        Assert.Equal(100UL, source.TotalQuantity);
        Assert.Equal(85UL, source.Retainers[0].Quantity);
        Assert.Equal(40UL, JsonSerializer.Deserialize<TransferPlan>(JsonSerializer.Serialize(visits))!.Definition.SourceHoldQuantity);
    }

    [Fact]
    public void FullyHeldStockDoesNotCauseAnUnnecessaryRelay()
    {
        var job = Job([1], (2, 100));
        job.SourceHoldQuantity = 100;
        var snapshots = new[] { Character(1, PeerA, 100), Character(2, PeerA) };
        Assert.Empty(JobPlanner.RequiredRelaySourcePeers(job, snapshots));
        Assert.Empty(JobPlanner.Plan(job, snapshots).Allocations);
    }

    [Fact]
    public void UnsignedMaximumHoldDoesNotOverflowAcrossAlreadyProtectedSources()
    {
        var job = Job([1, 2], (1, 1), (2, 1), (3, 1));
        job.SourceHoldQuantity = ulong.MaxValue;
        var plan = JobPlanner.PreviewFunding(job,
            [Character(1, PeerA, ulong.MaxValue), Character(2, PeerA, ulong.MaxValue), Character(3, PeerB)]);
        Assert.Empty(plan.Allocations);
        Assert.Equal(ulong.MaxValue, plan.ProtectedStock[1]);
        Assert.Equal(ulong.MaxValue, plan.ProtectedStock[2]);
        Assert.All(plan.SourceBudgets.Values, budget => Assert.Equal(0UL, budget));
    }

    [Fact]
    public void LegacyDefinitionDefaultsToNoHold()
    {
        var job = JsonSerializer.Deserialize<TransferJobDefinition>("{\"ItemId\":10155,\"Sources\":[1],\"Recipients\":[{\"CharacterId\":2,\"Quantity\":100}]}")!;
        var plan = JobPlanner.Plan(job, [Character(1, PeerA, 100), Character(2, PeerB)]);
        Assert.Equal(0UL, job.SourceHoldQuantity);
        Assert.Equal(100UL, plan.AllocatedQuantity);
        Assert.False(plan.ProtectedStock.ContainsKey(1));
    }

    [Theory]
    [InlineData(0UL, true, 101UL)]
    [InlineData(20UL, true, 121UL)]
    [InlineData(20UL, false, 101UL)]
    public void JournalRejectsRecipientOverProtectionOutsideSourceHold(ulong hold, bool recipientIsSource, ulong invalidProtected)
    {
        var job = Job(recipientIsSource ? [1, 2] : [1], (2, 100));
        job.QuantityMode = JobQuantityMode.RestockToTotal;
        job.SourceHoldQuantity = hold;
        var plan = JobPlanner.Plan(job, [Character(1, PeerA, 100), Character(2, PeerB, 100)]);
        plan.ProtectedStock[2] = invalidProtected;
        Assert.Throws<InvalidDataException>(() => TransferJobLedger.Create(plan));
    }
}
