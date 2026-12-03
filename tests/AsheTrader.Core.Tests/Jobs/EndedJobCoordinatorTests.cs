using AsheTrader.Workflow;
using AsheTrader.Core.Jobs;
using AsheTrader.Workflow.Native;
using Newtonsoft.Json;
using static AsheTrader.Core.Tests.Jobs.JobPlannerTests;
namespace AsheTrader.Core.Tests.Jobs;
public sealed class EndedJobCoordinatorTests
{
    private static WorkflowService Service() => new(PeerA, PeerB,
        new SimulatedCharacter { Id=1, PeerId=PeerA, Bags=600, BagLimit=1000, StackSize=999 },
        new SimulatedCharacter { Id=2, PeerId=PeerB, BagLimit=1000, StackSize=999 });
    private static SavedTransferJob Saved() => new() { Definition=Job([1], (2,100)), Meeting=new() { TerritoryId=20, AetheryteId=30 } };
    [Fact]
    public void RunningJobEndsImmediatelyAndNeverResumesAfterReload()
    {
        var service=Service(); service.StartJob(Saved());
        service.EndPausedJob(); var trace=service.Trace.Count;
        service.SimulateCoordinatorRestart(); service.Resume(); service.Tick();
        Assert.True(service.Run!.EndedByUser);
        Assert.Equal(CoordinatorStep.Finished,service.Run.Step);
        Assert.Equal(trace,service.Trace.Count);
        Assert.Empty(service.AutoRetainerRequests);
    }
    [Fact]
    public void NewJobDiscoversCurrentStockInsteadOfResumingOldPlan()
    {
        var service=Service(); var job=Saved(); service.StartJob(job);
        var oldId=service.Run!.RunId; service.EndPausedJob();
        service.Characters[1].Bags=35;
        service.StartJob(job); service.RunToTerminal();
        Assert.NotEqual(oldId,service.Run!.RunId);
        Assert.False(service.Run.EndedByUser);
        Assert.Equal(35UL,new TransferJobLedger(service.Run.Journal!).DeliveredTo(2));
        Assert.Equal(35U,service.Characters[2].Bags);
    }
    [Fact]
    public void LateResponseDoesNotModifyEndedJob()
    {
        var service=Service(); service.DeferGameCommand=_=>true; service.StartJob(Saved());
        service.RunUntil(r=>r.Pending.Any(p=>p.Response==null));
        var pending=service.Run!.Pending.First(p=>p.Response==null);
        service.EndPausedJob(); var before=JsonConvert.SerializeObject(service.Run);
        typeof(WorkflowService).GetMethod("AcceptResponse",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .Invoke(service,[pending.PeerId,new WorkerResponse { CommandId=pending.Command.Id,Success=true }]);
        Assert.Equal(before,JsonConvert.SerializeObject(service.Run));
    }
}
