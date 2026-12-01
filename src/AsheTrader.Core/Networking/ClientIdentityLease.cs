using System.Security.Cryptography;
using System.Text;

namespace AsheTrader.Core.Networking;

/// <summary>Process-lifetime file handles prevent two clients from owning the same journals or peer identity.</summary>
public sealed class ClientIdentityLease : IDisposable
{
    private readonly FileStream settingsLease;
    private readonly FileStream identityLease;
    public ClientIdentityLease(string directory, string configDirectory, Guid peerId)
    {
        if (peerId == Guid.Empty) throw new ArgumentException("Client identity is missing.", nameof(peerId));
        Directory.CreateDirectory(directory);
        var canonicalPath = Path.GetFullPath(configDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) canonicalPath = canonicalPath.ToUpperInvariant();
        var configHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPath)));
        settingsLease = Acquire(Path.Combine(directory, "config-" + configHash + ".lock"),
            "Another FFXIV instance is using this Ashe's Trader configuration. Use a separate Dalamud configuration folder for each instance.");
        try
        {
            identityLease = Acquire(Path.Combine(directory, $"identity-{peerId:N}.lock"),
                "Another FFXIV instance has the same Ashe's Trader identity. Use a fresh Ashe's Trader configuration for the additional instance; do not copy settings, credentials or job journals.");
        }
        catch { settingsLease.Dispose(); throw; }
    }
    private static FileStream Acquire(string path, string message)
    {
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new IOException(message, ex); }
    }
    public void Dispose() { identityLease.Dispose(); settingsLease.Dispose(); }
}
