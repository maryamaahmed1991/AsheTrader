using System.Numerics;

namespace AsheTrader.Workflow.Native;

public enum GameOperationKind { Login, Inspect, TravelMeeting, ScanRetainers, Withdraw, Deposit, ReadCachedInventory, ArrangeSaddlebags }

public sealed class TravelLocation
{
    public uint WorldId { get; set; }
    public uint TerritoryId { get; set; }
    public uint AetheryteId { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public Vector3 Position => new(X, Y, Z);
}

public sealed class GameOperation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public GameOperationKind Kind { get; set; }
    public ulong CharacterId { get; set; }
    public string CharacterName { get; set; } = string.Empty;
    public string World { get; set; } = string.Empty;
    public uint ItemId { get; set; }
    public bool HighQuality { get; set; }
    public uint Quantity { get; set; }
    public TravelLocation? Destination { get; set; }
    public ulong[] AllowedRetainerIds { get; set; } = [];
    public bool UseSaddlebags { get; set; }
    // Absolute goal for ArrangeSaddlebags: Quantity is the desired saddlebag count.
    // Persisted intent plus conserved total makes recovery safe without replaying a delta.
    public uint CargoExpectedTotal { get; set; }
    public uint SaddlebagBefore { get; set; }
    public uint PackedCargoBefore { get; set; }
}

public sealed record RetainerInventorySnapshot(ulong RetainerId, string Name, uint Quantity, bool Verified);

public sealed class GameOperationResult
{
    public Guid Id { get; set; }
    public bool Success { get; set; }
    public string Error { get; set; } = string.Empty;
    // A bounded startup recovery failed or found UI that must be reviewed locally.
    // Older workers omit this optional field and retain the existing retry behavior.
    public bool RequiresOperatorAttention { get; set; }
    public ulong CharacterId { get; set; }
    public uint BagQuantity { get; set; }
    // Live position only; zero for cache-only observations or older workers.
    public uint CurrentWorldId { get; set; }
    public uint BagCapacity { get; set; }
    // Shared physical empty slots, used to avoid counting the same space once per item.
    public uint? FreeBagSlots { get; set; }
    public uint StackSize { get; set; }
    public bool SaddlebagsAvailable { get; set; }
    public bool PremiumSaddlebagsAvailable { get; set; }
    public uint SaddlebagQuantity { get; set; }
    public uint SaddlebagCapacity { get; set; }
    public uint FreeSaddlebagSlots { get; set; }
    public uint MovedQuantity { get; set; }
    public bool MovementUncertain { get; set; }
    public StorageMovementCheckpoint? StorageCheckpoint { get; set; }
    public bool RetainerRosterVerified { get; set; }
    // Cache reads are read-only observations of another character, not live game operations.
    public bool CachedInventoryAvailable { get; set; }
    public bool RetainerRosterKnown { get; set; }
    public DateTimeOffset? CacheRetrievedAt { get; set; }
    public List<RetainerInventorySnapshot> Retainers { get; set; } = [];
    public DateTimeOffset ObservedAt { get; set; }
}
