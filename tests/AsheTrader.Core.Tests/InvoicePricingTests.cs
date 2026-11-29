using System.Net;
using System.Text.Json;
using AsheTrader.Core.Store;

namespace AsheTrader.Core.Tests;

public sealed class InvoicePricingTests
{
    [Fact] public void UnsetIsNotFreeAndQualityIsIndependent()
    {
        StoreStockItem[] items = [new(10155, "Fuel", false, 10), new(123, "Gear", true, 3)];
        Assert.Null(InvoicePricing.Quote(items, [new(10155, false, 5), new(123, false, 7)]));
        Assert.Equal(50, InvoicePricing.Quote(items, [new(10155, false, 5), new(123, true, 0)]));
        Assert.Equal(71, InvoicePricing.Quote(items, [new(10155, false, 5), new(123, true, 7)]));
    }
    [Fact] public void HugeQuotesCannotOverflowOrRound()
    {
        Assert.Null(InvoicePricing.Quote([new(123, "Gear", false, ulong.MaxValue)], [new(123, false, InvoicePricing.MaximumUnitPrice)]));
        Assert.Null(InvoicePricing.Quote([new(123, "Gear", false, 1)], [new(123, false, -1)]));
    }
    [Fact] public async Task ChangedPriceRequiresReviewInsteadOfUnattendedRetry()
    {
        using var api = new StoreApi(new ResponseHandler(HttpStatusCode.PreconditionFailed));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => api.Send<JsonElement>(new(1, "https://catalogue.example/", new('a', 64), "reader"), HttpMethod.Post, "v1/transfers/orders", new { }, CancellationToken.None));
        Assert.Equal(412, ex.Data["StoreHttpStatus"]);
        Assert.False(FriendRecoveryState.IsTransientServiceFailure(ex));
    }
    private sealed class ResponseHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("{}") });
    }
}
