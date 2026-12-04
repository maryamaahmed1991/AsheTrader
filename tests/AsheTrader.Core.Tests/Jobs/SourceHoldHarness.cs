namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    public string? AutomaticFriendRecoveryBlockReasonForTest { get; private set; }

    partial void BlockAutomaticFriendRecovery(string reason) => AutomaticFriendRecoveryBlockReasonForTest = reason;
}
