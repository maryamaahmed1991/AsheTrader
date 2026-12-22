using AsheTrader.Core.Networking;

namespace AsheTrader.Core.Tests.Networking;

public sealed class CachePageWindowTests
{
    [Fact]
    public void SlowSearchDoesNotBlockOtherStreamsOrExhaustTheChannel()
    {
        var window = new CachePageWindow();
        Guid first = default;
        foreach (var kind in new[] { "item-search-result", "inventory-sync-result", "ledger-page" })
        {
            for (var i = 0; i < CachePageWindow.PerStream; i++)
            {
                Assert.True(window.CanSend(kind, 1));
                var id = Guid.NewGuid();
                if (first == default) first = id;
                window.Sent(kind, id, 1);
            }
            Assert.False(window.CanSend(kind, 2));
        }
        Assert.True(6 * CachePageWindow.PerStream < LanPeer.QueueCapacity);
        window.Acknowledge(Guid.NewGuid());
        Assert.False(window.CanSend("item-search-result", 3));
        window.Acknowledge(first);
        window.Acknowledge(first);
        Assert.True(window.CanSend("item-search-result", 4));
        Assert.False(window.CanSend("ledger-page", 4));
        Assert.True(window.CanSend("ledger-page", 15_001));
        window.QueueReceipt(first);
        Assert.Equal(first, window.TakeReceipt());
        window.QueueReceipt(first);
        window.Reset();
        Assert.False(window.HasReceipts);
        Assert.True(window.CanSend("inventory-sync-result", 5));
    }
}
