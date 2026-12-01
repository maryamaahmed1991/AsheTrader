using System.Net;
using System.Net.Http.Json;
using AsheTrader.Core.Store;

namespace AsheTrader.Core.Tests;

public class OwedInvoiceTests
{
    private static readonly StoreAccess Reader = new(1, "https://store.example/stores/" + new string('a', 32) + "/", new string('b', 64), "reader");
    private static OwedInvoice Invoice(string state = "created") => new(Guid.NewGuid(), DateTimeOffset.UtcNow, [], 100, [], false, null,
        new(state, DateTimeOffset.UtcNow, "Seller", "Faerie", "ls-house:54:9:9:33", "Payments", "Retainer", null));

    [Theory]
    [InlineData("created", true)]
    [InlineData("queued", false)]
    [InlineData("active", false)]
    [InlineData("attention", false)]
    [InlineData("cancelled", false)]
    public void TravelRequiresConfirmedUnpaidListingAndValidAddress(string state, bool canTravel)
    {
        var invoice = Invoice(state);
        Assert.Equal(canTravel, invoice.CanTravel);
        Assert.False((invoice with { Paid = true }).CanTravel);
        Assert.False((invoice with { Total = 0 }).CanTravel);
        Assert.False((invoice with { Payment = invoice.Payment! with { HouseAddress = "/li injected" } }).CanTravel);
        Assert.False((invoice with { Payment = null }).CanTravel);
    }
    [Fact]
    public async Task UsesReaderCredentialAndHostedPathAcrossPagesWithoutDroppingOlderInvoices()
    {
        var a = Invoice(); var b = Invoice() with { CreatedAt = a.CreatedAt.AddDays(-2) }; var calls = 0;
        using var api = new StoreApi(new Handler(request =>
        {
            Assert.Equal(Reader.Token, request.Headers.Authorization?.Parameter);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.StartsWith(Reader.Url + "v1/billing/owed", request.RequestUri!.ToString());
            Assert.DoesNotContain(Reader.Token, request.RequestUri.ToString());
            if (++calls == 1) return new("Shop", [a], a.Id.ToString());
            Assert.Equal("?before=" + a.Id, request.RequestUri.Query);
            return new("Shop", [b], null);
        }));
        var result = await OwedInvoiceReader.Read(api, Reader, CancellationToken.None);
        Assert.Equal(new[] { a.Id, b.Id }, result.Items.Select(i => i.Id)); Assert.Equal(2, calls);
    }
    [Fact]
    public async Task RejectsManagementCredentialsAndMalformedOrLoopingResponses()
    {
        var invoice = Invoice(); var calls = 0;
        using var api = new StoreApi(new Handler(_ => { calls++; return new("Shop", [invoice], invoice.Id.ToString()); }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => OwedInvoiceReader.Read(api, Reader with { Role = "owner" }, CancellationToken.None));
        Assert.Equal(0, calls);
        await Assert.ThrowsAsync<InvalidDataException>(() => OwedInvoiceReader.Read(api, Reader, CancellationToken.None));
        Assert.Equal(2, calls);
        using var invalid = new StoreApi(new Handler(_ => new("Shop", null!, null)));
        await Assert.ThrowsAsync<InvalidDataException>(() => OwedInvoiceReader.Read(invalid, Reader, CancellationToken.None));
    }
    private sealed class Handler(Func<HttpRequestMessage, OwedInvoicePage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(reply(request)) });
    }
}
