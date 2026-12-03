using AsheTrader.Core;
using AsheTrader.Core.Jobs;
using AsheTrader.Workflow;
using static AsheTrader.Core.Tests.Jobs.JobPlannerTests;
namespace AsheTrader.Core.Tests.Jobs;
public sealed class RunPreviewTests
{
    private static (Guid,CharacterProfile) Person(ulong id,Guid peer) => (peer,new() { ContentId=id, Name=$"Character {id}",World="Test world",InventoryFreeSlots=100,InventorySlotsRetrievedAt=DateTimeOffset.UtcNow });
    private static RunPreviewResult Build(SavedTransferJob job,CoordinatorRun run,params (Guid,CharacterProfile)[] roster)
        => RunPreviewBuilder.Build(job,run,roster,[new(1,"Test world",1,"Test DC",1)],_=>999);
    private static CoordinatorRun Scan(SavedTransferJob job,Guid recipientPeer) => new() { Job=job,DiscoveryOnly=true,Step=CoordinatorStep.Finished,
        Snapshots=new() { [1]=Character(1,PeerA,50),[2]=Character(2,recipientPeer) } };
    [Fact] public void DirectRouteShowsFundedQuantityAndShortfall()
    {
        var job=new SavedTransferJob { Definition=Job([1],(2,100)) }; var run=Scan(job,PeerB);
        var preview=Build(job,run,Person(1,PeerA),Person(2,PeerB));
        var route=Assert.Single(preview.Routes); Assert.Null(route.Relay); Assert.Equal(50UL,Assert.Single(route.Items).Quantity);
        Assert.Contains(preview.Notes,n=>n.Contains("50 short"));
    }
    [Fact] public void SameAccountRouteChoosesOtherAccountRelay()
    {
        var job=new SavedTransferJob { Definition=Job([1],(2,50)) }; var run=Scan(job,PeerA);
        var preview=Build(job,run,Person(1,PeerA),Person(2,PeerA),Person(9,PeerB));
        Assert.Equal(9UL,Assert.Single(preview.Routes).Relay); Assert.Empty(job.Definition.RelayCharacters);
    }
    [Fact] public void MultipleItemsCombineIntoOneCharacterRoute()
    {
        var job=new SavedTransferJob { Definition=Job([1],(2,50)) }; var second=Job([1],(2,50));second.ItemId=123;job.AdditionalItems.Add(second);
        var run=Scan(job,PeerB); run.ActiveItemIndex=1;
        run.CompletedItems.Add(new() { ItemIndex=0,Definition=job.Definition,Snapshots=new(run.Snapshots) });
        Assert.Equal(2,Assert.Single(Build(job,run,Person(1,PeerA),Person(2,PeerB)).Routes).Items.Length);
    }
    [Fact] public void ChangedSetupInvalidatesOldPreview()
    {
        var job=new SavedTransferJob { Definition=Job([1],(2,50)) };var run=Scan(job,PeerB);
        var changed=new SavedTransferJob { Definition=Job([1],(2,20)) };
        Assert.Empty(Build(changed,run,Person(1,PeerA),Person(2,PeerB)).Routes);
    }
}
