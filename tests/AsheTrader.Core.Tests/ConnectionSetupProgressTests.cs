using System.Text.Json;
using AsheTrader.Core.Ui;

namespace AsheTrader.Core.Tests;

public sealed class ConnectionSetupProgressTests
{
    [Fact]
    public void FirstVisitOpensOnceAndDismissalSurvivesReload()
    {
        var progress = new ConnectionSetupProgress();
        Assert.True(progress.Visit(false));
        Assert.Equal(ConnectionSetupState.InProgress, progress.State);
        progress.Step = 2;
        progress.Dismiss();
        progress = JsonSerializer.Deserialize<ConnectionSetupProgress>(JsonSerializer.Serialize(progress))!;
        Assert.False(progress.Visit(false));
        Assert.Equal(ConnectionSetupState.Dismissed, progress.State);
        progress.Open(false, false);
        Assert.Equal(ConnectionSetupState.InProgress, progress.State);
        Assert.Equal(2, progress.Step);
    }

    [Fact]
    public void ExistingUsersAreNotInterruptedButCanOpenChecks()
    {
        var progress = new ConnectionSetupProgress();
        Assert.True(progress.Visit(true));
        Assert.Equal(ConnectionSetupState.Dismissed, progress.State);
        progress.Open(true, true);
        Assert.Equal(3, progress.Step);
        progress.Complete();
        Assert.False(progress.Visit(true));
        Assert.Equal(ConnectionSetupState.Completed, progress.State);
        progress.Open(false, true);
        Assert.Equal(2, progress.Step);
    }

    [Fact]
    public void ReloadKeepsActiveStepAndOldOrMalformedConfigGetsSafeDefaults()
    {
        var prefs = new WorkspacePreferences { ConnectionSetup = new() { State = ConnectionSetupState.InProgress, Step = 1, UseInvitation = true } };
        var restored = JsonSerializer.Deserialize<WorkspacePreferences>(JsonSerializer.Serialize(prefs))!;
        restored.Normalize();
        Assert.Equal(1, restored.ConnectionSetup.Step);
        Assert.True(restored.ConnectionSetup.UseInvitation);
        Assert.False(restored.ConnectionSetup.Visit(false));
        restored.ConnectionSetup = null!;
        restored.Normalize();
        Assert.True(restored.ConnectionSetup.Visit(false));
        restored.ConnectionSetup.State = (ConnectionSetupState)999;
        restored.ConnectionSetup.Step = 900;
        restored.Normalize();
        Assert.Equal(ConnectionSetupState.Unseen, restored.ConnectionSetup.State);
        Assert.Equal(4, restored.ConnectionSetup.Step);
    }
}
