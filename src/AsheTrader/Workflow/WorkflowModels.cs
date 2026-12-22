using AsheTrader.Core;
using AsheTrader.Core.Jobs;
using AsheTrader.Workflow.Native;

namespace AsheTrader.Workflow;

public sealed class WorkflowSettings
{
    public Guid PeerId { get; set; } = Guid.NewGuid();
    public string PeerName { get; set; } = Environment.MachineName;
    public bool SameComputer { get; set; }
    public string BindAddress { get; set; } = "";
    public string ConnectAddress { get; set; } = "";
    public int Port { get; set; } = 45874;
    public string PairingKey { get; set; } = "";
    public Guid? ExpectedRemotePeerId { get; set; }
    public bool AllowRemoteControl { get; set; }
    public bool? RememberedHost { get; set; }
    public bool AutoConnect { get; set; } = true;
    public bool ResumeAfterReconnect { get; set; } = true;
    public List<SavedTransferJob> Jobs { get; set; } = [];
    public Dictionary<ulong, TravelLocation> StorageRoutes { get; set; } = [];
    public Dictionary<ulong, ulong[]> AllowedRetainers { get; set; } = [];
}

public sealed class SavedTransferJob
{
    public bool EnableAutoRetainerAfterCompletion { get; set; }
    public TransferJobDefinition Definition { get; set; } = new();
    // Keep the original first-item field so saved single-item jobs need no destructive migration.
    public List<TransferJobDefinition> AdditionalItems { get; set; } = [];
    [Newtonsoft.Json.JsonIgnore]
    public IEnumerable<TransferJobDefinition> ItemDefinitions => new[] { Definition }.Concat(AdditionalItems);
    public TravelLocation Meeting { get; set; } = new();
}

public sealed class PeerRoster
{
    public int ProtocolVersion { get; set; }
    public Guid PeerId { get; set; }
    public string Name { get; set; } = "";
    public bool ControlEnabled { get; set; }
    public List<CharacterProfile> Characters { get; set; } = [];
}

public enum WorkerCommandKind { Game, PreviewBatch, ReceiveBatch, SendBatch, EnableAutoRetainer, PauseAutoRetainer }

public sealed class WorkerCommand
{
    // Ephemeral grouping for read-only discovery. Older peers read one line at a time.
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public Guid? DiscoveryPass { get; set; }
    public List<TradeLine> TradeItems { get; set; } = [];
    public bool ShouldSerializeTradeItems() => TradeItems.Count != 0;
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public WorkerCommandKind Kind { get; set; }
    public GameOperation Operation { get; set; } = new();
    public CharacterProfile? Partner { get; set; }
}

public sealed class WorkerResponse
{
    // Optional on a verified visit receipt. An older client omits it and gets the
    // normal live inspection pass. Never send the rest of the recipient's bags.
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public uint? SettledFreeBagSlots { get; set; }
    public List<TradeItemObservation> TradeItems { get; set; } = [];
    public Guid CommandId { get; set; }
    public bool Success { get; set; }
    public bool Ready { get; set; }
    public bool Unchanged { get; set; }
    public bool Ambiguous { get; set; }
    public bool OperatorReviewed { get; set; }
    public bool AutoReconciled { get; set; }
    public bool NeverStarted { get; set; }
    public uint? BeforeQuantity { get; set; }
    public uint? CurrentQuantity { get; set; }
    public string Error { get; set; } = "";
    public uint Quantity { get; set; }
    public GameOperationResult? Observation { get; set; }
}

public sealed class WorkerRecord
{
    public List<TradeItemObservation> TradeBaselines { get; set; } = [];
    public List<TradeItemObservation> TradeTallyItems { get; set; } = [];
    public string Fingerprint { get; set; } = "";
    public WorkerCommand Command { get; set; } = new();
    public uint? BeforeQuantity { get; set; }
    public WorkerResponse? Response { get; set; }
    public bool TradeStarted { get; set; }
    public Guid? TradeTallyRound { get; set; }
    public uint? TradeTallyCurrent { get; set; }
    public StorageMovementCheckpoint? StorageCheckpoint { get; set; }
}

public sealed class PendingCommand
{
    // Monotonic time belongs to this live dispatch only, never a restored journal.
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public long? LiveIssuedAt { get; set; }
    public bool InventoryAdjustmentApplied { get; set; }
    public uint? AppliedStorageQuantity { get; set; }
    public bool StorageRecoveryRequested { get; set; }
    // Resume acknowledges this command's startup stop; its saved reply may still
    // be queried to retire the original operation before fresh preparation.
    public bool OperatorAttentionAcknowledged { get; set; }
    public int CargoRecoveryAttempts { get; set; }
    // Null means the active item; a value identifies a completed item whose received stock is being stored.
    public int? InventoryItemIndex { get; set; }
    public Guid PeerId { get; set; }
    public WorkerCommand Command { get; set; } = new();
    public WorkerResponse? Response { get; set; }
    public bool Ready { get; set; }
}

public enum CoordinatorStep
{
    DiscoverLogin, DiscoverScan, Plan, SelectLeg, LoginSender, LoginReceiver,
    InspectSender, Withdraw, InspectReceiver, Deposit, TravelSender, TravelReceiver,
    PreviewBatch, ArmReceiver, SendBatch, AwaitTrade, Finished,
    // Append new states so existing numeric journal states keep their meaning.
    RelayLogin, RelayInspect, DepositPreviousItem, DiscoverCache, PrepareParticipants, ScheduledStart
}

public enum ParticipantPreparationStage { Login, Inspect, Withdraw, Deposit, Travel, Ready }

/// <summary>One sequential stream of native operations on one PC.</summary>
public sealed class ParticipantPreparation
{
    public ulong CharacterId { get; set; }
    public Guid PeerId { get; set; }
    public ParticipantPreparationStage Stage { get; set; }
    public uint StorageQuantity { get; set; }
    public int? InventoryItemIndex { get; set; }
}

public sealed class TransferPreparation
{
    public ParticipantPreparation Sender { get; set; } = new();
    public ParticipantPreparation Receiver { get; set; } = new();
    public bool Recovering { get; set; }
    public bool ReplanRequested { get; set; }
}

public sealed class CoordinatorRun
{
    public bool EndedByUser { get; set; }
    public bool NeedsAttention { get; set; }
    public Guid RunId { get; set; } = Guid.NewGuid();
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public Guid? ScheduleOccurrenceId { get; set; }
    public Guid? FriendRequestId { get; set; }
    public string ScheduleName { get; set; } = "";
    public Dictionary<ulong, string> CharacterLabels { get; set; } = [];
    public List<TradeHistoryNote> HistoryNotes { get; set; } = [];
    public bool CompletedNormally { get; set; }
    public List<PendingCommand> CompletionCommands { get; set; } = [];
    // Legacy journals leave this false and finish through their original recovery path.
    public bool VisitMode { get; set; }
    public bool PreserveLegacyItemOrder { get; set; }
    public bool VisitPlanningComplete { get; set; }
    public Dictionary<int, VisitItemState> VisitItems { get; set; } = [];
    public PreparedVisit? Visit { get; set; }
    public VisitTradeBatch? VisitBatch { get; set; }
    public ulong LastVisitSenderId { get; set; }
    public ulong LastVisitReceiverId { get; set; }
    public bool DiscoveryOnly { get; set; }
    public SavedTransferJob Job { get; set; } = new();
    public int ActiveItemIndex { get; set; }
    public List<CoordinatorItemResult> CompletedItems { get; set; } = [];
    public Dictionary<Guid, ulong> AutomaticRelays { get; set; } = [];
    public List<ulong> RejectedRelayCharacters { get; set; } = [];
    public ulong? RelayCandidateId { get; set; }
    public Guid? RelayCandidatePeerId { get; set; }
    public int? PreviousItemDepositIndex { get; set; }
    public ulong PreviousItemDepositCharacterId { get; set; }
    [Newtonsoft.Json.JsonIgnore]
    public TransferJobDefinition ActiveDefinition => ActiveItemIndex >= 0 && ActiveItemIndex < TotalItemCount
        ? Job.ItemDefinitions.ElementAt(ActiveItemIndex)
        : throw new InvalidDataException("The saved job's active item index is invalid.");
    [Newtonsoft.Json.JsonIgnore]
    public int TotalItemCount => 1 + Job.AdditionalItems.Count;
    [Newtonsoft.Json.JsonIgnore]
    public bool HasShortages => Journal?.Plan.HasShortage == true || CompletedItems.Any(item => item.Journal?.Plan.HasShortage == true)
        || VisitItems.Values.Any(item => item.Journal?.Plan.HasShortage == true);
    [Newtonsoft.Json.JsonIgnore]
    public bool HasSkippedCharacters => SkippedCharacters.Count != 0 || ItemSkipReason.Length != 0
        || CompletedItems.Any(item => item.SkippedCharacters.Count != 0 || item.ItemSkipReason.Length != 0)
        || VisitItems.Values.Any(item => item.SkippedCharacters.Count != 0 || item.ItemSkipReason.Length != 0);
    public Dictionary<ulong, JobCharacterSnapshot> Snapshots { get; set; } = [];
    public List<ulong> DiscoveryOrder { get; set; } = [];
    public int DiscoveryIndex { get; set; }
    public Dictionary<ulong, string> DiscoveryNotes { get; set; } = [];
    public Dictionary<ulong, string> SkippedCharacters { get; set; } = [];
    public string ItemSkipReason { get; set; } = "";
    public CoordinatorStep Step { get; set; }
    public TransferJobJournal? Journal { get; set; }
    public Guid AllocationId { get; set; }
    public int LegIndex { get; set; }
    public uint DesiredQuantity { get; set; }
    public uint SenderBagQuantity { get; set; }
    public uint SenderBagCapacity { get; set; }
    public uint SenderStackSize { get; set; }
    public uint ReceiverCapacity { get; set; }
    // Relay capacity is an execution hint refreshed by live inspections and committed exact-item trades.
    // The ledger, not this hint, remains authoritative for cargo ownership and delivered quantities.
    public Dictionary<ulong, uint> RelayCapacity { get; set; } = [];
    public ulong? RelayFlushCharacterId { get; set; }
    public TravelLocation? EffectiveMeeting { get; set; }
    public List<CollectionRouteStop>? CollectionRoute { get; set; }
    public Dictionary<ulong, uint> ObservedWorlds { get; set; } = [];
    public bool MeetingPinned { get; set; }
    public string MeetingDataCenterName { get; set; } = "";
    public string MeetingReason { get; set; } = "";
    public string MeetingWorldName { get; set; } = "";
    public int EstimatedWorldTravelers { get; set; }
    public int ConfiguredWorldTravelers { get; set; }
    // Verified pickups are progress information only; only a confirmed trade counts as delivery.
    public Dictionary<ulong, ulong> Withdrawn { get; set; } = [];
    public Dictionary<ulong, ulong> Deposited { get; set; } = [];
    public Guid? TradeOperationId { get; set; }
    public TransferPreparation? Preparation { get; set; }
    public TradeRecoveryState? TradeRecovery { get; set; }
    public int ConsecutiveEmptyTrades { get; set; }
    public List<PendingCommand> Pending { get; set; } = [];
    public bool Paused { get; set; }
    public string Status { get; set; } = "";
}

/// <summary>Completed item ledger and rules remain fixed; its storage counter can advance when later items need room.</summary>
public sealed class CoordinatorItemResult
{
    public int ItemIndex { get; set; }
    public TransferJobDefinition Definition { get; set; } = new();
    public bool DiscoveryOnly { get; set; }
    public TransferJobJournal? Journal { get; set; }
    public Dictionary<ulong, JobCharacterSnapshot> Snapshots { get; set; } = [];
    public Dictionary<ulong, string> SkippedCharacters { get; set; } = [];
    public string ItemSkipReason { get; set; } = "";
    public Dictionary<ulong, ulong> Withdrawn { get; set; } = [];
    public Dictionary<ulong, ulong> Deposited { get; set; } = [];
    public Dictionary<Guid, ulong> AutomaticRelays { get; set; } = [];
}

public sealed record ManualResolution(Guid CommandId, bool Transferred, bool StorageVerifiedOnly = false);

public sealed record TradeTallyRequest(Guid CommandId, Guid RoundId);
public sealed record TradeTallyReply(Guid CommandId, Guid RoundId, bool Ready, bool Retryable, WorkerResponse? Result, string Error = "");
public sealed record AutomaticTradeResolution(Guid CommandId, Guid RoundId, bool Transferred, uint? ExpectedBefore, uint? ExpectedCurrent)
{
    public List<TradeItemObservation> ExpectedItems { get; init; } = [];
}

public sealed class TradeItemObservation
{
    public uint ItemId { get; set; }
    public bool HighQuality { get; set; }
    public uint? BeforeQuantity { get; set; }
    public uint? CurrentQuantity { get; set; }
    public uint Quantity { get; set; }
}
public sealed record TradeResolutionReply(Guid CommandId, Guid RoundId, WorkerResponse? Result, string Error = "");

public sealed class TradeRecoveryState
{
    public Guid RoundId { get; set; } = Guid.NewGuid();
    public bool? Transferred { get; set; }
    public Dictionary<Guid, WorkerResponse> Tallies { get; set; } = [];
    public Dictionary<Guid, WorkerResponse> Acknowledgements { get; set; } = [];
}

/// <summary>Records an operator's bounded storage review without inventing a completed movement.</summary>
internal static class StorageReconciliation
{
    public static bool IsStorage(WorkerCommand command) => command.Kind == WorkerCommandKind.Game
        && command.Operation.Kind is GameOperationKind.Deposit or GameOperationKind.Withdraw;

    public static bool IsReviewed(WorkerResponse? response) => response is
        { Success: false, OperatorReviewed: true, Ambiguous: false, Observation: { Success: false, MovementUncertain: false } };

    public static WorkerResponse Review(WorkerCommand command, WorkerResponse? response, uint currentBagQuantity)
    {
        if (!IsStorage(command) || command.Operation.Quantity == 0 || response == null
            || response.CommandId != command.Id || response.Observation is not { } observation
            || observation.Id != command.Operation.Id || observation.CharacterId != command.Operation.CharacterId
            || observation.MovedQuantity > command.Operation.Quantity || response.Success || response.NeverStarted)
            throw new InvalidOperationException("This storage operation has no recorded observation that can be reviewed safely.");
        if (IsReviewed(response)) return response;
        if (!response.Ambiguous || !observation.MovementUncertain)
            throw new InvalidOperationException("This storage operation is not awaiting an uncertain-movement review.");
        if (currentBagQuantity != observation.BagQuantity)
            throw new InvalidOperationException("The current item/quality bag count differs from the recorded storage-stop count. This review cannot be accepted.");
        var reviewed = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkerResponse>(
            Newtonsoft.Json.JsonConvert.SerializeObject(response))!;
        reviewed.Success = false;
        reviewed.Ambiguous = false;
        reviewed.OperatorReviewed = true;
        reviewed.Quantity = observation.MovedQuantity;
        reviewed.CurrentQuantity = currentBagQuantity;
        reviewed.Observation!.Success = false;
        reviewed.Observation.MovementUncertain = false;
        reviewed.Error = $"Operator confirmed that only the recorded {observation.MovedQuantity:N0} item(s) moved. The job remains paused; use Resume / reconcile to continue from verified progress.";
        reviewed.Observation.Error = reviewed.Error;
        return reviewed;
    }
}
