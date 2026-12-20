using AsheTrader.Core.Store;
using AsheTrader.Core.Ui;

namespace AsheTrader.Core.Tests.Ui;

public sealed class OrderDeliveryQuantitiesTests
{
    private static readonly StoreStockItem[] Requested = [new(1, "Coke", false, 1_000), new(2, "Sap", true, 500)];
    private const string Partial = "{\"Items\":[{\"ItemId\":1,\"HighQuality\":false,\"Delivered\":300},{\"ItemId\":2,\"HighQuality\":true,\"Delivered\":0}]}";

    [Fact]
    public void UnpublishedAmountsStayUnknownInsteadOfClaimingNoDelivery()
    {
        var view = OrderDeliveryQuantities.Create(Requested, null, null, false);
        Assert.All(view.Items, item => { Assert.Null(item.Confirmed); Assert.Null(item.Remaining); });
        Assert.False(view.CanInvoice);
        Assert.False(view.InvalidEvidence);
    }

    [Fact]
    public void ActiveCheckpointShowsPartialSuccessWithoutBecomingBillable()
    {
        var view = OrderDeliveryQuantities.Create(Requested, null, Partial, true);
        Assert.Equal(300UL, view.Items[0].Confirmed);
        Assert.Equal(700UL, view.Items[0].Remaining);
        Assert.Equal(0UL, view.Items[1].Confirmed);
        Assert.True(view.HasUncertain);
        Assert.False(view.CanInvoice);
    }

    [Fact]
    public void FinalPartialReceiptIsBillableOnlyForItsConfirmedAmounts()
    {
        var view = OrderDeliveryQuantities.Create(Requested, Partial,
            "{\"Items\":[{\"ItemId\":1,\"HighQuality\":false,\"Delivered\":900}]}", true);
        Assert.Equal(300UL, view.Items[0].Confirmed);
        Assert.True(view.CanInvoice);
        Assert.True(view.HasShortfall);
        Assert.True(view.HasUncertain);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Items\":[{\"ItemId\":1,\"HighQuality\":false,\"Delivered\":1001}]}")]
    [InlineData("{\"Items\":[{\"ItemId\":1,\"HighQuality\":true,\"Delivered\":10}]}")]
    [InlineData("{\"Items\":[{\"ItemId\":1,\"HighQuality\":false,\"Delivered\":10},{\"ItemId\":1,\"HighQuality\":false,\"Delivered\":10}]}")]
    [InlineData("{\"Items\":[{\"ItemId\":1,\"HighQuality\":false,\"Delivered\":-1}]}")]
    public void InvalidFinalEvidenceDoesNotFallBackToOlderCheckpointOrInventBillableAmounts(string receipt)
    {
        var view = OrderDeliveryQuantities.Create(Requested, receipt, Partial, false);
        Assert.True(view.InvalidEvidence);
        Assert.False(view.CanInvoice);
        Assert.All(view.Items, item => Assert.Null(item.Confirmed));
    }

    [Fact]
    public void MissingItemEvidenceDoesNotTreatRemainingStockAsConfirmedShortfall()
    {
        var view = OrderDeliveryQuantities.Create(Requested, null,
            "{\"Items\":[{\"ItemId\":1,\"HighQuality\":false,\"Delivered\":1000}]}", false);
        Assert.Equal(0UL, view.Items[0].Remaining);
        Assert.Null(view.Items[1].Confirmed);
        Assert.Null(view.Items[1].Remaining);
    }
}
