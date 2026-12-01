using System.Text.Json;

namespace AsheTrader.Core.Networking;

public sealed record LocalClientEndpoint(Guid PeerId, string Name, int Port, int ProcessId,
    bool Connected, DateTimeOffset UpdatedAt);

/// <summary>Same-user rendezvous hints only. No credentials or commands are stored here;
/// every connection still requires the normal authenticated transport handshake.</summary>
public sealed class LocalClientDirectory(string directory) : IDisposable
{
    private string? publishedPath;
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsheTrader", "LocalClients");

    public void Publish(Guid peerId, string name, int port, int processId, bool connected, DateTimeOffset now)
    {
        if (peerId == Guid.Empty || port is < 1 or > 65535 || processId <= 0)
            throw new ArgumentException("A local coordinator needs a valid identity, process and listening port.");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{peerId:N}.json");
        if (publishedPath != null && publishedPath != path) throw new InvalidOperationException("The local client identity cannot change while advertising.");
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new LocalClientEndpoint(peerId,
                DiscoveryProtocol.CleanName(name), port, processId, connected, now)));
            File.Move(temporary, path, true);
            publishedPath = path;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public IReadOnlyList<LocalClientEndpoint> Snapshot(Guid localPeerId, DateTimeOffset now)
    {
        if (!Directory.Exists(directory)) return [];
        var entries = new List<LocalClientEndpoint>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").Take(256))
        {
            try
            {
                // Shared metadata is untrusted, even on the same machine.
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length is <= 0 or > 4096) continue;
                var entry = JsonSerializer.Deserialize<LocalClientEndpoint>(stream);
                if (entry == null || entry.PeerId == Guid.Empty || entry.PeerId == localPeerId
                    || entry.Port is < 1 or > 65535 || entry.ProcessId <= 0
                    || entry.UpdatedAt > now.AddSeconds(5) || now - entry.UpdatedAt > TimeSpan.FromSeconds(20)
                    || Path.GetFileNameWithoutExtension(path) != entry.PeerId.ToString("N")) continue;
                entries.Add(entry with { Name = DiscoveryProtocol.CleanName(entry.Name ?? "") });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return entries.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.PeerId).ToArray();
    }

    public void Withdraw()
    {
        if (publishedPath == null) return;
        try { File.Delete(publishedPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        publishedPath = null;
    }
    public void Dispose() => Withdraw();
}
