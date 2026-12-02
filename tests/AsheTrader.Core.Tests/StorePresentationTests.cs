using AsheTrader.Core.Store;
using Xunit;

namespace AsheTrader.Core.Tests;

public class StorePresentationTests
{
    [Fact]
    public void UnknownAndStaleSuppliersNeverAppearReady()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal("unknown", StorePresentation.Readiness(null, now));
        Assert.Equal("unknown", StorePresentation.Readiness(new("unknown", null), now));
        Assert.Equal("unreachable", StorePresentation.Readiness(new("ready", now.AddSeconds(-151)), now));
        Assert.Equal("unreachable", StorePresentation.Readiness(new("ready", null), now));
        Assert.Equal("unreachable", StorePresentation.Readiness(new("ready", now.AddMinutes(5)), now));
        Assert.Equal("ready", StorePresentation.Readiness(new("ready", now.AddSeconds(-60)), now));
        Assert.Equal("busy", StorePresentation.Readiness(new("busy", now), now));
        Assert.Equal("disabled", StorePresentation.Readiness(new("disabled", now), now));
        Assert.Equal("unknown", StorePresentation.Readiness(new("other", now), now));
    }
    [Theory]
    [InlineData("Ceruleum Tank", "coke, CERU", true)]
    [InlineData("Coke", " , ", true)]
    [InlineData("Hardened Sap", "coke, fuel", false)]
    public void ItemFiltersUseCommaSeparatedPartialNames(string name, string query, bool match)
        => Assert.Equal(match, StorePresentation.MatchesItems(name, query));
}
