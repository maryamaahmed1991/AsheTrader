using System.Net;
using AsheTrader.Core.Networking;

namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    private readonly LocalClientDirectory localDirectory = new(LocalClientDirectory.DefaultDirectory);
    private IReadOnlyList<LocalClientEndpoint> localCoordinators = [];
    private long localDirectoryAt;
    public IReadOnlyList<LocalClientEndpoint> LocalCoordinators => localCoordinators;
    public string LocalClientStatus { get; private set; } = "Looking for coordinators on this PC…";

    private void UpdateLocalDirectory(long now, bool force = false)
    {
        if (!force && now < localDirectoryAt) return;
        localDirectoryAt = now + 3000;
        try
        {
            if (friendOrder == null && Settings.SameComputer && host && PairingEnabled && peer.BoundPort > 0)
                localDirectory.Publish(Settings.PeerId, Settings.PeerName, peer.BoundPort, Environment.ProcessId, Connected, DateTimeOffset.UtcNow);
            else localDirectory.Withdraw();
            localCoordinators = localDirectory.Snapshot(Settings.PeerId, DateTimeOffset.UtcNow);
            LocalClientStatus = localCoordinators.Count == 0
                ? "No local coordinator yet. In the other game window, select Same PC and Start local coordinator."
                : $"{localCoordinators.Count} local coordinator(s) found. A pairing key or trusted invitation is still required.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            localCoordinators = [];
            LocalClientStatus = "Local instance discovery is unavailable: " + ex.Message;
        }
    }

    public void ConnectLocal(LocalClientEndpoint endpoint)
    {
        RequireIdle();
        if (!Settings.SameComputer) throw new InvalidOperationException("Select Same PC first.");
        if (Settings.ExpectedRemotePeerId.HasValue && Settings.ExpectedRemotePeerId != endpoint.PeerId)
            throw new InvalidOperationException("This is not the remembered client. Forget the old link before pairing another client.");
        var current = localDirectory.Snapshot(Settings.PeerId, DateTimeOffset.UtcNow)
            .SingleOrDefault(x => x.PeerId == endpoint.PeerId && x.Port == endpoint.Port && !x.Connected)
            ?? throw new InvalidOperationException("That coordinator is no longer available. Wait for the list to refresh.");
        Settings.ConnectAddress = IPAddress.Loopback.ToString();
        Settings.Port = current.Port;
        plugin.Save();
        if (plugin.SettingsError.Length > 0) throw new IOException(plugin.SettingsError);
        BeginConnect(current.PeerId);
    }

    private void ReconnectLocal()
    {
        var endpoint = localCoordinators.FirstOrDefault(x => x.PeerId == Settings.ExpectedRemotePeerId && !x.Connected);
        if (endpoint == null) { deviceStatus = "Waiting for the trusted game instance on this PC."; return; }
        Settings.ConnectAddress = IPAddress.Loopback.ToString();
        Settings.Port = endpoint.Port;
        StartConnecting(endpoint.PeerId);
    }
}
