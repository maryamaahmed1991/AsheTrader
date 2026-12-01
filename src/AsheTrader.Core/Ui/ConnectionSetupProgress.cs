namespace AsheTrader.Core.Ui;

public enum ConnectionSetupState { Unseen, InProgress, Dismissed, Completed }

/// <summary>Presentation-only onboarding state; never changes pairing or starts game actions.</summary>
public sealed class ConnectionSetupProgress
{
    public ConnectionSetupState State { get; set; }
    public int Step { get; set; }
    public bool UseInvitation { get; set; }

    public void Normalize()
    {
        if (!Enum.IsDefined(State)) State = ConnectionSetupState.Unseen;
        Step = Math.Clamp(Step, 0, 4);
    }

    public bool Visit(bool previouslyConfigured)
    {
        Normalize();
        if (State != ConnectionSetupState.Unseen) return false;
        State = previouslyConfigured ? ConnectionSetupState.Dismissed : ConnectionSetupState.InProgress;
        Step = 0;
        return true;
    }

    public void Open(bool connected, bool previouslyConfigured)
    {
        Normalize();
        Step = connected ? 3 : previouslyConfigured ? 2 : Math.Min(Step, 2);
        State = ConnectionSetupState.InProgress;
    }

    public void Dismiss() => State = ConnectionSetupState.Dismissed;
    public void Complete() { State = ConnectionSetupState.Completed; Step = 4; }
}
