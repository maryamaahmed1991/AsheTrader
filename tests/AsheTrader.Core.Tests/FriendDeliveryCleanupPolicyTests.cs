using AsheTrader.Core.Store;
using Newtonsoft.Json;

namespace AsheTrader.Core.Tests;

public sealed class FriendDeliveryCleanupPolicyTests
{
    private static readonly Guid Supplier = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Guest = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OrdinaryPair = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Request = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Run = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static FriendOrder Order() => new(Request, "source", "reader", Supplier, Guest,
        new("123", "Recipient", "World"), [], "active", DateTimeOffset.UnixEpoch, null);
    private static EndedFriendRunIdentity Ended() => new(Run, Request, Request, Request, true, true, false);

    [Fact]
    public void EndedRequestRestoresTransportAfterReloadWithoutMakingJournalResumable()
    {
        var run = JsonConvert.DeserializeObject<EndedFriendRunIdentity>(JsonConvert.SerializeObject(Ended()));
        Assert.True(FriendDeliveryCleanupPolicy.IsMatchingStopArchive(Order(), Supplier, run,
            Run, Request, Supplier, true, run));
        Assert.True(FriendDeliveryCleanupPolicy.CanRestoreTransport(Order(), Supplier, run,
            localIdle: true, matchingArchive: true, unrelatedStopPending: false));
        // Even a willing, connected pair must never resume the ended gameplay.
        Assert.False(FriendRecoveryState.CanResumeJournal(true, true, true, true, run.Finished, true, true, true));
    }

    [Theory]
    [InlineData("request")]
    [InlineData("host")]
    [InlineData("guest-empty")]
    [InlineData("guest-self")]
    [InlineData("completed-order")]
    [InlineData("run-empty")]
    [InlineData("job")]
    [InlineData("friend-id")]
    [InlineData("occurrence")]
    [InlineData("unfinished")]
    [InlineData("paused-only")]
    [InlineData("completed-normally")]
    public void CleanupCannotAdmitOtherRequestsOrPausedAndCompletedRuns(string mismatch)
    {
        var order = Order(); var run = Ended();
        switch (mismatch)
        {
            case "request": order = order with { Id = Guid.NewGuid() }; break;
            case "host": order = order with { HostPeer = OrdinaryPair }; break;
            case "guest-empty": order = order with { GuestPeer = Guid.Empty }; break;
            case "guest-self": order = order with { GuestPeer = Supplier }; break;
            case "completed-order": order = order with { State = "completed" }; break;
            case "run-empty": run = run with { RunId = Guid.Empty }; break;
            case "job": run = run with { JobId = Guid.NewGuid() }; break;
            case "friend-id": run = run with { FriendRequestId = null }; break;
            case "occurrence": run = run with { OccurrenceId = Guid.NewGuid() }; break;
            case "unfinished": run = run with { Finished = false }; break;
            case "paused-only": run = run with { EndedByUser = false }; break;
            case "completed-normally": run = run with { CompletedNormally = true }; break;
        }
        Assert.False(FriendDeliveryCleanupPolicy.IsEndedSupplierRun(order, Supplier, run));
        Assert.False(FriendDeliveryCleanupPolicy.CanRestoreTransport(order, Supplier, run, true, true, false));
    }

    [Theory]
    [InlineData("run")]
    [InlineData("job")]
    [InlineData("caller")]
    [InlineData("incoming")]
    [InlineData("audit-missing")]
    [InlineData("audit-other-run")]
    [InlineData("audit-not-ended")]
    public void AStopArchiveMustBelongToTheSameEndedSupplierRun(string mismatch)
    {
        var archiveRun = Run; var job = Request; var caller = Supplier; var outgoing = true;
        EndedFriendRunIdentity? audit = Ended();
        switch (mismatch)
        {
            case "run": archiveRun = Guid.NewGuid(); break;
            case "job": job = Guid.NewGuid(); break;
            case "caller": caller = OrdinaryPair; break;
            case "incoming": outgoing = false; break;
            case "audit-missing": audit = null; break;
            case "audit-other-run": audit = Ended() with { RunId = Guid.NewGuid() }; break;
            case "audit-not-ended": audit = Ended() with { EndedByUser = false }; break;
        }
        Assert.False(FriendDeliveryCleanupPolicy.IsMatchingStopArchive(Order(), Supplier, Ended(),
            archiveRun, job, caller, outgoing, audit));
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void CleanupStillWaitsForOtherLocalWorkAndUnrelatedStops(bool idle, bool matching, bool unrelated) =>
        Assert.False(FriendDeliveryCleanupPolicy.CanRestoreTransport(Order(), Supplier, Ended(), idle, matching, unrelated));

    [Fact]
    public void LegacyOrdinaryPairTargetCanBeCorrectedOnlyWithMatchingUnacknowledgedEvidence()
    {
        Assert.True(FriendDeliveryCleanupPolicy.CanCorrectStopTarget(Order(), Supplier, Ended(),
            true, false, OrdinaryPair, [Supplier, Guest, Supplier]));
        Assert.False(FriendDeliveryCleanupPolicy.CanCorrectStopTarget(Order(), Supplier, Ended(),
            true, true, OrdinaryPair, [Supplier, Guest]));
        Assert.False(FriendDeliveryCleanupPolicy.CanCorrectStopTarget(Order(), Supplier, Ended(),
            false, false, OrdinaryPair, [Supplier, Guest]));
        Assert.False(FriendDeliveryCleanupPolicy.CanCorrectStopTarget(Order(), Supplier, Ended(),
            true, false, OrdinaryPair, [Supplier, Guest, OrdinaryPair]));
        Assert.False(FriendDeliveryCleanupPolicy.CanCorrectStopTarget(Order(), Supplier, Ended(),
            true, false, OrdinaryPair, [Guid.Empty]));
        Assert.False(FriendDeliveryCleanupPolicy.CanCorrectStopTarget(Order(), Supplier, Ended(),
            true, false, Guest, [Supplier, Guest]));
        Assert.False(FriendDeliveryCleanupPolicy.CanCorrectStopTarget(Order(), Supplier, Ended(),
            true, false, Guid.Empty, [Supplier, Guest]));
    }
}
