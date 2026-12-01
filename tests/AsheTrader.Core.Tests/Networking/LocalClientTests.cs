using System.Net;
using System.Text.Json;
using AsheTrader.Core.Networking;

namespace AsheTrader.Core.Tests.Networking;

public sealed class LocalClientTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "AsheTraderTests", Guid.NewGuid().ToString("N"));
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow;
    public LocalClientTests() => Directory.CreateDirectory(root);

    [Fact]
    public void SeparateConfigurationsDiscoverOneAnotherWithoutSharingCredentials()
    {
        var hostId = Guid.NewGuid(); var guestId = Guid.NewGuid();
        using var hostLease = new ClientIdentityLease(root, Path.Combine(root, "account-a"), hostId);
        using var guestLease = new ClientIdentityLease(root, Path.Combine(root, "account-b"), guestId);
        using var host = new LocalClientDirectory(root);
        using var guest = new LocalClientDirectory(root);
        host.Publish(hostId, "Account A", 47123, 101, false, now);
        var found = Assert.Single(guest.Snapshot(guestId, now));
        Assert.Equal(hostId, found.PeerId); Assert.Equal(47123, found.Port);
        Assert.Empty(host.Snapshot(hostId, now));
        Assert.DoesNotContain("key", File.ReadAllText(Path.Combine(root, $"{hostId:N}.json")), StringComparison.OrdinalIgnoreCase);
        host.Publish(hostId, "Account A", 47124, 101, true, now.AddSeconds(3));
        found = Assert.Single(guest.Snapshot(guestId, now.AddSeconds(3)));
        Assert.Equal(47124, found.Port); Assert.True(found.Connected);
        host.Withdraw(); Assert.Empty(guest.Snapshot(guestId, now.AddSeconds(3)));
    }

    [Fact]
    public void LeasesBlockSharedConfigurationAndCopiedIdentityAndReleaseOnDispose()
    {
        var identity = Guid.NewGuid(); var config = Path.Combine(root, "account-a");
        using (var lease = new ClientIdentityLease(root, config, identity))
        {
            Assert.Throws<IOException>(() => new ClientIdentityLease(root, config, Guid.NewGuid()));
            Assert.Throws<IOException>(() => new ClientIdentityLease(root, Path.Combine(root, "account-b"), identity));
            // Failed identity acquisition must release the other configuration's lock.
            using var valid = new ClientIdentityLease(root, Path.Combine(root, "account-b"), Guid.NewGuid());
        }
        using var reloaded = new ClientIdentityLease(root, config, identity);
    }

    [Fact]
    public void CrashedAndMalformedAdvertisementsAreIgnored()
    {
        using var registry = new LocalClientDirectory(root);
        var valid = new LocalClientEndpoint(Guid.NewGuid(), "Account", 12345, 55, false, now);
        void Write(LocalClientEndpoint entry) => File.WriteAllText(Path.Combine(root, $"{entry.PeerId:N}.json"), JsonSerializer.Serialize(entry));
        Write(valid);
        Write(valid with { PeerId = Guid.NewGuid(), UpdatedAt = now.AddSeconds(-21) });
        Write(valid with { PeerId = Guid.NewGuid(), UpdatedAt = now.AddMinutes(1) });
        Write(valid with { PeerId = Guid.NewGuid(), Port = 0 });
        Write(valid with { PeerId = Guid.NewGuid(), Port = 65536 });
        Write(valid with { PeerId = Guid.NewGuid(), ProcessId = 0 });
        File.WriteAllText(Path.Combine(root, "bad.json"), "not json");
        File.WriteAllText(Path.Combine(root, "mismatched-name.json"), JsonSerializer.Serialize(valid));
        File.WriteAllText(Path.Combine(root, "large.json"), new string('x', 5000));
        Assert.Equal(valid, Assert.Single(registry.Snapshot(Guid.NewGuid(), now)));
        Assert.Empty(registry.Snapshot(Guid.NewGuid(), now.AddSeconds(21)));
    }

    [Fact]
    public async Task TwoLocalPairsUseIndependentPortsAndAuthenticatedSessions()
    {
        using var a = new LanPeer(); using var b = new LanPeer();
        using var c = new LanPeer(); using var d = new LanPeer();
        var keyA = LanPeer.GeneratePairingKey(); var keyC = LanPeer.GeneratePairingKey();
        var aId = Guid.NewGuid(); var cId = Guid.NewGuid();
        a.StartHost(IPAddress.Loopback, 0, keyA, aId);
        c.StartHost(IPAddress.Loopback, 0, keyC, cId);
        Assert.NotEqual(a.BoundPort, c.BoundPort);
        await Task.WhenAll(b.ConnectAsync(IPAddress.Loopback, a.BoundPort, keyA, Guid.NewGuid()),
            d.ConnectAsync(IPAddress.Loopback, c.BoundPort, keyC, Guid.NewGuid()));
        Assert.Equal(aId, b.RemotePeerId); Assert.Equal(cId, d.RemotePeerId);
        var message = new PeerMessage("test", Guid.NewGuid(), null, "pair A only");
        b.Send(message);
        PeerMessage? received = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !a.TryReceive(out received)) await Task.Delay(10);
        Assert.Equal(message, received); Assert.False(c.TryReceive(out _)); Assert.False(d.TryReceive(out _));
    }

    public void Dispose() => Directory.Delete(root, true);
}
