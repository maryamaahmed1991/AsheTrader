using AsheTrader.Core.Ui;
namespace AsheTrader.Core.Tests.Ui;
public sealed class ActivityTimelineTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
    private string FileName=>Path.Combine(root,"timeline.json");
    private static ActivityEntry Entry(string key,ActivityState state,DateTimeOffset at)=>new(key,"Transfers","Test","Details",state,at,3);
    [Fact] public void MilestonesPersistWithoutDuplicatingProgressOrRestartNotifications()
    {
        var timeline=new ActivityTimeline(FileName);var entry=Entry("run",ActivityState.Working,DateTimeOffset.UtcNow);
        Assert.True(timeline.Observe(entry));Assert.False(timeline.Observe(entry with { Detail="More progress" }));
        Assert.True(timeline.Observe(entry with { State=ActivityState.Completed,At=entry.At.AddSeconds(1) }));timeline.Flush();
        var loaded=new ActivityTimeline(FileName);Assert.Equal(2,loaded.Entries.Count);
        Assert.False(loaded.Observe(entry with { State=ActivityState.Completed }));
    }
    [Fact] public void OlderEvictedHistoryDoesNotChurnTheRetainedWindow()
    {
        var timeline=new ActivityTimeline(FileName);var now=DateTimeOffset.UtcNow;
        for(var i=0;i<1100;i++)timeline.Observe(Entry(i.ToString(),ActivityState.Completed,now.AddSeconds(i)));
        var revision=timeline.Revision;
        for(var i=0;i<100;i++)Assert.False(timeline.Observe(Entry(i.ToString(),ActivityState.Completed,now.AddSeconds(i))));
        Assert.Equal(1000,timeline.Entries.Count);Assert.Equal(revision,timeline.Revision);
    }
    [Fact] public void NotificationsAreOptInAndSeparateAttentionFromCompletion()
    {
        var preferences=new ActivityPreferences();Assert.False(preferences.ShouldNotify(ActivityState.Completed));
        preferences.NotifyAttention=true;Assert.True(preferences.ShouldNotify(ActivityState.Shortfall));
        Assert.True(preferences.ShouldNotify(ActivityState.Attention));Assert.False(preferences.ShouldNotify(ActivityState.Paused));
        Assert.False(preferences.ShouldNotify(ActivityState.Completed));
    }
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
