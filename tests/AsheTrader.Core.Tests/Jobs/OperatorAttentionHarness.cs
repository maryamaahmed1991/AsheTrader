namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    public void AcceptResponseForAttentionTest(Guid sourcePeer, WorkerResponse response) => AcceptResponse(sourcePeer, response);
    public void ResumeAfterAttentionForTest()
    {
        AutomaticFriendRecoveryBlockReasonForTest = null;
        Resume();
    }
    public static bool IsOperatorAttentionFailureForTest(WorkerCommand command, WorkerResponse response) =>
        IsOperatorAttentionFailure(command, response);
}
