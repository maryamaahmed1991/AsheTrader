using AsheTrader.Core.Jobs;
using AsheTrader.Core.Store;

namespace AsheTrader.Core.Tests.Store;

public class SupplyStockScanTests
{
    [Fact]
    public void OverlappingProvidersRetainTheirOwnQualityAndItemPermissions()
    {
        var scan = new SupplyStockScan([
            new() { ItemId = 100, Sources = [1, 2], SourceHoldQuantity = 6 },
            new() { ItemId = 100, HighQuality = true, Sources = [2] },
            new() { ItemId = 200, Sources = [1], SourceHoldQuantity = 1 },
            new() { ItemId = 300, Sources = [1], SourceHoldQuantity = 20 }
        ]);
        Assert.Equal(new ulong[] { 1, 2 }, scan.ProviderIds.Order());
        scan.Observe(1, new(100, false), 8);
        scan.Observe(1, new(100, false), 2); // a retainer of provider 1
        scan.Observe(2, new(100, false), 3);
        scan.Observe(1, new(100, true), 99);
        scan.Observe(2, new(100, true), 5);
        scan.Observe(1, new(200, false), 4);
        scan.Observe(2, new(200, false), 99);
        scan.Observe(3, new(200, false), 99);
        scan.Observe(1, new(300, false), 20);
        scan.Observe(1, new(400, false), 14);
        var stock = scan.Publishable(new Dictionary<uint, string> { [100] = "A", [200] = "B", [300] = "C" });
        Assert.Equal(new StoreStockItem[] { new(100, "A", false, 7), new(100, "A", true, 5), new(200, "B", false, 3) }, stock);
    }

    [Fact]
    public void SixSharedItemsRequireOneRosterPassAndOneReadPerOwner()
    {
        var names = Enumerable.Range(101, 6).ToDictionary(id => (uint)id, id => $"Item {id}");
        var providers = Enumerable.Range(1, 45).Select(id => (ulong)id).ToList();
        var scan = new SupplyStockScan(names.Keys.Select(id => new TransferJobDefinition
            { ItemId = id, Sources = [.. providers], SourceHoldQuantity = 10 }));
        var ownerReads = 0;
        foreach (var provider in scan.ProviderIds)
        {
            for (var owner = 0; owner < 11; owner++) // personal bags and ten retainers
            {
                ownerReads++;
                foreach (var id in names.Keys) scan.Observe(provider, new(id, false), 7);
            }
        }
        Assert.Equal(45, scan.ProviderIds.Count);
        Assert.Equal(495, ownerReads);
        var result = scan.Publishable(names);
        Assert.Equal(6, result.Length);
        Assert.All(result, row => Assert.Equal(3455UL, row.Quantity));
    }

    [Fact]
    public void InvalidDefinitionsCannotWidenTheProviderSelection()
    {
        Assert.Throws<InvalidOperationException>(() => new SupplyStockScan([new() { ItemId = 10, Sources = [] }]));
        Assert.Throws<InvalidOperationException>(() => new SupplyStockScan([new() { ItemId = 10, Sources = [0] }]));
        Assert.Throws<InvalidOperationException>(() => new SupplyStockScan([
            new() { ItemId = 10, Sources = [1] }, new() { ItemId = 10, Sources = [2] }]));
    }
}
