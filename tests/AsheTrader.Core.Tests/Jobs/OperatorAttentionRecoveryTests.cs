using AsheTrader.Core.Jobs;
using AsheTrader.Workflow;
using AsheTrader.Workflow.Native;
using Newtonsoft.Json;
using static AsheTrader.Core.Tests.Jobs.JobPlannerTests;

namespace AsheTrader.Core.Tests.Jobs;

public sealed class OperatorAttentionRecoveryTests
{
    private const string Failure = "The idle retainer list did not close. Review this client before resuming.";

    [Theory]
    [InlineData(1UL)]
    [InlineData(2UL)]
    public void LocalAndRemoteNativeAttentionFailuresHoldRecoveryAndPreserveEvidence(ulong failedCharacter)
    {
        var service = new WorkflowService(PeerA, PeerB, Sim(1, PeerA, 100), Sim(2, PeerB))
        {
            TransformResult = (command, result) =>
            {
                if (command.Operation.Kind == GameOperationKind.Login && command.Operation.CharacterId == failedCharacter)
                {
                    result.Success = false;
                    result.RequiresOperatorAttention = true;
                    result.Error = Failure;
                }
                return result;
            },
        };
        service.StartJob(Saved(Job([1], (2, 50))));
        service.RunToTerminal();

        Assert.True(service.Run!.Paused);
        Assert.Equal(Failure, service.AutomaticFriendRecoveryBlockReasonForTest);
        Assert.Equal(Failure, service.LastError);
        Assert.Empty(service.Trades);
        var persisted = JsonConvert.DeserializeObject<CoordinatorRun>(service.SavedJson)!;
        var failure = Assert.Single(persisted.Pending, pending => pending.Response?.Observation?.RequiresOperatorAttention == true);
        Assert.Equal(failedCharacter, failure.Response!.Observation!.CharacterId);
        Assert.False(failure.Response.Success);

        // The operator fixes the UI and resumes. Querying the original durable
        // failure must retire that command, without holding the same stop again.
        service.TransformResult = null;
        service.ResumeAfterAttentionForTest();
        var resumed = JsonConvert.DeserializeObject<CoordinatorRun>(service.SavedJson)!;
        Assert.True(Assert.Single(resumed.Pending, pending => pending.Command.Id == failure.Command.Id).OperatorAttentionAcknowledged);
        service.RunToTerminal();
        Assert.False(service.Run.Paused, service.LastError);
        Assert.Equal(CoordinatorStep.Finished, service.Run.Step);
        Assert.Null(service.AutomaticFriendRecoveryBlockReasonForTest);
        Assert.Equal(50U, Assert.Single(service.Trades).Quantity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnknownCommandOrWrongPeerCannotHoldRecovery(bool wrongPeer)
    {
        var service = new WorkflowService(PeerA, PeerB, Sim(1, PeerA, 100), Sim(2, PeerB))
        {
            DeferGameCommand = command => command.Operation.Kind == GameOperationKind.Login && command.Operation.CharacterId == 1,
        };
        service.StartJob(Saved(Job([1], (2, 50))));
        service.RunUntil(_ => service.DeferredGameCommands.Count == 1);
        var command = Assert.Single(service.DeferredGameCommands);
        var response = Failed(command);
        if (!wrongPeer) response.CommandId = Guid.NewGuid();

        service.AcceptResponseForAttentionTest(wrongPeer ? PeerB : PeerA, response);

        Assert.Null(service.AutomaticFriendRecoveryBlockReasonForTest);
        Assert.False(service.Run!.Paused);
        Assert.Null(Assert.Single(service.Run.Pending, pending => pending.Command.Id == command.Id).Response);
    }

    [Theory]
    [InlineData("none", true)]
    [InlineData("trade", false)]
    [InlineData("command", false)]
    [InlineData("operation", false)]
    [InlineData("character", false)]
    [InlineData("ready", false)]
    [InlineData("success", false)]
    [InlineData("observation-success", false)]
    [InlineData("reviewed", false)]
    [InlineData("reconciled", false)]
    [InlineData("legacy", false)]
    public void WorkerAndCoordinatorClassificationRequireMatchingFailedNativeEvidence(string mismatch, bool expected)
    {
        var id = Guid.NewGuid();
        var command = new WorkerCommand { Id = id, Kind = WorkerCommandKind.Game,
            Operation = new GameOperation { Id = id, CharacterId = 1, Kind = GameOperationKind.Login } };
        var response = Failed(command);
        switch (mismatch)
        {
            case "trade": command.Kind = WorkerCommandKind.ReceiveBatch; break;
            case "command": response.CommandId = Guid.NewGuid(); break;
            case "operation": response.Observation!.Id = Guid.NewGuid(); break;
            case "character": response.Observation!.CharacterId = 2; break;
            case "ready": response.Ready = true; break;
            case "success": response.Success = true; break;
            case "observation-success": response.Observation!.Success = true; break;
            case "reviewed": response.OperatorReviewed = true; break;
            case "reconciled": response.AutoReconciled = true; break;
            case "legacy": response.Observation!.RequiresOperatorAttention = false; break;
        }

        Assert.Equal(expected, WorkflowService.IsOperatorAttentionFailureForTest(command, response));
    }

    private static WorkerResponse Failed(WorkerCommand command) => new()
    {
        CommandId = command.Id, Error = Failure,
        Observation = new() { Id = command.Operation.Id, CharacterId = command.Operation.CharacterId,
            RequiresOperatorAttention = true, Error = Failure },
    };

    private static SimulatedCharacter Sim(ulong id, Guid peer, uint bags = 0) => new()
    {
        Id = id, PeerId = peer, Bags = bags, BagLimit = 2000, BagSlotLimit = 20, StackSize = 999,
        Retainers = new() { [id + 1000] = 0 },
    };

    private static SavedTransferJob Saved(TransferJobDefinition definition) => new()
    {
        Definition = definition,
        Meeting = new() { WorldId = 10, TerritoryId = 20, AetheryteId = 30, X = 1, Y = 2, Z = 3 },
    };
}
