using AsheTrader.Core.Ui;

namespace AsheTrader.Core.Tests.Ui;

public sealed class OrderDeliveryTimelineTests
{
    [Theory]
    [InlineData(false, false, "Ending delivery")]
    [InlineData(true, false, "Waiting for recipient")]
    [InlineData(false, true, "Waiting for supplier")]
    [InlineData(true, true, "Finalizing delivery")]
    public void AcknowledgmentsDistinguishAnOfflineClientFromAFinalizedJob(bool supplier, bool recipient, string expected)
    {
        var view = OrderStopPresentation.Create(supplier, recipient);
        Assert.Equal(expected, view.Label);
        Assert.DoesNotContain("Resume", view.Detail);
        Assert.DoesNotContain("Completed", view.Label);
    }

    [Theory]
    [InlineData("movement-uncertain", true, false)]
    [InlineData("movement-reconciled", true, true)]
    [InlineData("attention", true, false)]
    [InlineData("recovering", true, false)]
    [InlineData("delivery-confirmed", false, true)]
    [InlineData("client-stopped", false, true)]
    public void HistoryFilterKeepsBothTheProblemAndItsResolution(string kind, bool issue, bool success)
    {
        var view = OrderEventPresentation.Create(kind);
        Assert.Equal(issue, view.Issue);
        Assert.Equal(success, view.Success);
    }

    [Fact]
    public void UnknownMilestoneDoesNotClaimSuccess()
    {
        var view = OrderEventPresentation.Create("new-server-event");
        Assert.Equal("Delivery update", view.Label);
        Assert.False(view.Success);
    }
}
