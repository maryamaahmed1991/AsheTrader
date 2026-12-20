using System.Numerics;
using System.Text.Json;
using AsheTrader.Core.Ledger;
using AsheTrader.Core.Search;

namespace AsheTrader.Core.Tests;

public sealed class LedgerValuationTests
{
    [Fact]
    public void ValuesNetChangesNotOpeningCoverageOrHeldStockAndExcludesGil()
    {
        LedgerRow[] rows = [new(new(5120, false), 10000, 50000, 30, 10, 60020), new(new(1, false), 0, 0, 1000, 0, 1000)];
        var total = LedgerValuation.Evaluate(rows, new Dictionary<uint, long> { [5120] = 125, [1] = 1 });
        Assert.Equal(new BigInteger(2500), total.NetValue);
        Assert.Equal((1, 1, 0), (total.ObservedItems, total.PricedItems, total.UnpricedItems));
        Assert.Equal(60020, rows[0].Closing);
    }

    [Fact]
    public void UnpricedIsDistinctFromDeliberateZeroAndQualitiesShareOneExactItemPrice()
    {
        LedgerRow[] rows = [new(new(5120, false), 0, 0, 10, 0, 10), new(new(5120, true), 0, 0, 0, 3, 0),
            new(new(10155, false), 0, 0, 100, 0, 100), new(new(8000, false), 0, 0, 500, 0, 500)];
        var total = LedgerValuation.Evaluate(rows, new Dictionary<uint, long> { [5120] = 200, [10155] = 0 });
        Assert.Equal(new BigInteger(1400), total.NetValue);
        Assert.Equal((3, 2, 1), (total.ObservedItems, total.PricedItems, total.UnpricedItems));
    }

    [Fact]
    public void PartialNamesResolveDistinctExactItemsWithoutTransferringTheirPrices()
    {
        LedgerPriceItem[] catalogue = [new(1, "Gil"), new(10, "Copper Ring"), new(11, "Copper Ore"), new(12, "Coke"), new(10, "Copper Ring")];
        var matches = LedgerValuation.ResolveItems(catalogue, "COPPER, copper ring");
        Assert.Equal(new uint[] { 11, 10 }, matches.Select(i => i.ItemId));
        var values = matches.Select(i => new LedgerRow(new(i.ItemId, false), 0, 0, 2, 0, 2));
        var total = LedgerValuation.Evaluate(values, new Dictionary<uint, long> { [10] = 100 });
        Assert.Equal(new BigInteger(200), total.NetValue);
        Assert.Equal(1, total.UnpricedItems);
    }

    [Fact]
    public void ValuesBeyondDecimalAndLongRangeRemainExact()
    {
        LedgerRow[] rows = [new(new(2, false), 0, 0, long.MaxValue, 0, long.MaxValue),
            new(new(3, false), 0, 0, long.MaxValue, 0, long.MaxValue)];
        var prices = new Dictionary<uint, long> { [2] = long.MaxValue, [3] = long.MaxValue };
        Assert.Equal(new BigInteger(long.MaxValue) * long.MaxValue * 2, LedgerValuation.Evaluate(rows, prices).NetValue);
        Assert.Equal(-new BigInteger(long.MaxValue) * long.MaxValue,
            LedgerValuation.Evaluate([new(new(2, false), long.MaxValue, 0, 0, long.MaxValue, 0)], prices).NetValue);
    }

    [Theory]
    [InlineData("", true, null)]
    [InlineData("0", true, 0L)]
    [InlineData("123456", true, 123456L)]
    [InlineData("9223372036854775807", true, long.MaxValue)]
    [InlineData("9223372036854775808", false, null)]
    [InlineData("-1", false, null)]
    [InlineData("1.5", false, null)]
    [InlineData("1e3", false, null)]
    public void UnitPricesAreOptionalNonnegativeWholeGil(string text, bool valid, long? expected)
    {
        Assert.Equal(valid, LedgerValuation.TryReadUnitPrice(text, out var price));
        Assert.Equal(expected, price);
    }

    [Fact]
    public void PricesRoundTripPerListAndDraftChangesNeverMutateSavedPrices()
    {
        var a = new SavedItemSearch { Name = "A", Query = "coke" }; var b = new SavedItemSearch { Name = "B", Query = "coke" };
        var settings = new LedgerPreferences { Lists = [a, b], SelectedList = a.Id,
            ListPrices = new() { [a.Id] = new() { [5120] = 100 }, [b.Id] = new() { [5120] = 200 } } };
        var draft = LedgerValuation.CopyPrices(settings.ListPrices); draft[a.Id][5120] = 999; draft.Remove(b.Id);
        Assert.Equal(100, settings.ListPrices[a.Id][5120]); Assert.True(settings.ListPrices.ContainsKey(b.Id));
        var restored = JsonSerializer.Deserialize<LedgerPreferences>(JsonSerializer.Serialize(settings))!; restored.Normalize();
        LedgerRow[] rows = [new(new(5120, false), 0, 0, 2, 0, 2)];
        Assert.Equal(new BigInteger(200), LedgerValuation.Evaluate(rows, restored.ListPrices[a.Id]).NetValue);
        Assert.Equal(new BigInteger(400), LedgerValuation.Evaluate(rows, restored.ListPrices[b.Id]).NetValue);
        restored.Lists.Remove(a); restored.Lists.RemoveAll(l => l.Id == a.Id); restored.Normalize();
        Assert.False(restored.ListPrices.ContainsKey(a.Id)); Assert.Null(restored.SelectedList);
    }

    [Fact]
    public void LegacyPreferencesStartUnpricedAndInvalidOrOrphanedValuesAreRemoved()
    {
        var legacy = JsonSerializer.Deserialize<LedgerPreferences>("{\"Lists\":[]}")!; legacy.Normalize(); Assert.Empty(legacy.ListPrices);
        var list = new SavedItemSearch { Name = "Materials" };
        var p = new LedgerPreferences { Lists = [list], ListPrices = new() { [list.Id] = new() { [0] = 5, [1] = 10, [2] = -5, [3] = 0 }, [Guid.NewGuid()] = new() { [4] = 200 } } };
        p.Normalize(); Assert.Single(p.ListPrices); Assert.Equal(new Dictionary<uint, long> { [3] = 0 }, p.ListPrices[list.Id]);
    }

    [Fact]
    public void UsesSelectedPeriodAndAccountProjectionIncludingInternalTransfers()
    {
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var a = new LedgerBook(Guid.NewGuid()); var b = new LedgerBook(Guid.NewGuid());
        void Capture(LedgerBook book, int day, long quantity, ulong character)
        { var batch = book.Prepare("Account", start.AddDays(day), [new(character + ":0", character, "Alt", "full", [new(5120, false, quantity)])])!; book.Apply(batch); }
        Capture(a, -1, 100, 1); Capture(b, -1, 20, 2);
        Capture(a, 0, 120, 1); Capture(a, 1, 70, 1); Capture(b, 1, 70, 2);
        var prices = new Dictionary<uint, long> { [5120] = 100 };
        var daily = new LedgerPeriod(start.AddDays(1), start.AddDays(2));
        Assert.Equal(new BigInteger(-5000), LedgerValuation.Evaluate(LedgerProjection.Build(a.Batches, daily), prices).NetValue);
        Assert.Equal(BigInteger.Zero, LedgerValuation.Evaluate(LedgerProjection.Build(a.Batches.Concat(b.Batches), daily), prices).NetValue);
        var monthly = LedgerPeriod.Create(new(2026, 12, 15), true, TimeZoneInfo.Utc);
        Assert.Equal(new BigInteger(2000), LedgerValuation.Evaluate(LedgerProjection.Build(a.Batches.Concat(b.Batches), monthly), prices).NetValue);
    }
}
