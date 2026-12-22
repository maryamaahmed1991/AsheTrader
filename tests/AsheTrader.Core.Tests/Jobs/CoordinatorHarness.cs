using AsheTrader.Core;
using AsheTrader.Core.Jobs;
using AsheTrader.Workflow.Native;
using Newtonsoft.Json;

namespace AsheTrader.Workflow;

/// <summary>
/// Test-only other half of the production TransferCoordinator partial. Only transport, persistence,
/// and game commands are faked; the coordinator's actual transitions and command sequencing run unchanged.
/// </summary>
public sealed partial class WorkflowService
{
    private readonly HarnessPlugin plugin = new();
    private readonly HarnessExecutor executor = new();
    private readonly HarnessPeer peer;
    private readonly WorkflowSettings settings;
    private readonly Dictionary<ulong, SimulatedCharacter> characters;
    private readonly Dictionary<Guid, ulong> loggedIn = [];
    private readonly Dictionary<Guid, WorkerResponse> durableResponses = [];
    private readonly Dictionary<Guid, WorkerCommand> receivedCommands = [];
    private readonly Dictionary<Guid, Guid> commandOwners = [];
    private readonly Dictionary<Guid, uint> tradeBeforeQuantities = [];
    private readonly Dictionary<Guid, (Guid Round, uint Current)> tradeTallies = [];
    private readonly Dictionary<Guid, List<TradeItemObservation>> tradeBeforeItems = [];
    private readonly Dictionary<Guid, (Guid Round, List<TradeItemObservation> Items)> tradeItemTallies = [];
    private readonly Dictionary<Guid, WorkerCommand> deferredGameCommands = [];
    private readonly Dictionary<Guid, Guid> activeCommandsByPeer = [];
    private WorkerCommand? armedReceiver;
    private WorkerCommand? deferredSender;
    private uint armedBefore;
    private readonly bool host = true;
    private readonly bool journalHealthy = true;
    private bool HasAcceptedConnection => Connected;
    public Dictionary<Guid, int> AutoRetainerRequests { get; } = [];
    public Dictionary<Guid, int> AutoRetainerPauseRequests { get; } = [];
    public string? AutoRetainerPauseFailure { get; set; }
    public void StartScheduledForTest(SavedTransferJob job, Guid occurrence) => Start(job, false, occurrence, "Weekly supplies");
    public void StartShopForTest(SavedTransferJob job) => Start(job, false, job.Definition.Id, "Friend request", job.Definition.Id);
    public bool OmitSettlementSlots { get; set; }
    public void RetryPendingForTest() { resendAt = 0; Tick(); }
    private readonly object? activeWorker = null;
    private string error = string.Empty;
    private WorkflowSettings Settings => settings;
    private IReadOnlyList<RouteWorld> RoutingWorlds() => TestWorlds;
    private void RecordDiagnostic(string message) => Diagnostics.Add(message);
    private uint PlanningItemStackSize() => 999;

    public CoordinatorRun? Run { get; private set; }
    public PeerRoster? RemoteRoster { get; private set; }
    public bool Connected { get; set; } = true;
    public string LastError => error;
    public string SavedJson { get; private set; } = "null";
    public List<SimulatedCommandTrace> Trace { get; } = [];
    public List<SimulatedTrade> Trades { get; } = [];
    public List<SimulatedMixedTrade> MixedTrades { get; } = [];
    public List<string> Diagnostics { get; } = [];
    public List<RouteWorld> TestWorlds { get; set; } = [new(1, "Home World", 1, "Home DC", 1)];
    public IReadOnlyDictionary<ulong, SimulatedCharacter> Characters => characters;
    public Func<WorkerCommand, GameOperationResult, GameOperationResult>? TransformResult { get; set; }
    public uint? DepositMovementLimit { get; set; }
    public uint? WithdrawMovementLimit { get; set; }
    public bool RejectNextSenderBeforeStart { get; set; }
    public bool DeferTradeCompletion { get; set; }
    public HashSet<Guid> StoppedTradeCommands { get; } = [];
    public bool StorageMenusClosed { get; set; } = true;
    public bool CompletionDispatchAllowed { get; set; } = true;
    // The worker still persists the result. A subsequent query can recover a lost response.
    public Predicate<WorkerCommand>? SuppressInitialResponse { get; set; }
    public Predicate<WorkerCommand>? SuppressAutomaticResolutionReply { get; set; }
    public Action<WorkerCommand>? BeforeAutomaticResolution { get; set; }
    public Predicate<WorkerCommand>? DeferGameCommand { get; set; }
    public IReadOnlyCollection<WorkerCommand> DeferredGameCommands => deferredGameCommands.Values.ToArray();
    public IReadOnlyDictionary<Guid, Guid> ActiveCommandsByPeer => activeCommandsByPeer;
    public int PeakActivePeerCount { get; private set; }

    public void ReleaseDeferredGameCommand(Guid commandId)
    {
        if (!deferredGameCommands.Remove(commandId, out var command))
            throw new InvalidOperationException("The requested game command is not deferred.");
        ExecuteGame(command, commandOwners[commandId]);
    }

    public void ReleaseDeferredGameCommandsForPeer(Guid peerId)
    {
        var command = deferredGameCommands.Values.Single(command => commandOwners[command.Id] == peerId);
        ReleaseDeferredGameCommand(command.Id);
    }

    public void SetCachedFreeSlots(ulong characterId, uint? freeSlots)
    {
        var profile = AllCharacters().Single(entry => entry.Character.ContentId == characterId).Character;
        profile.InventoryFreeSlots = freeSlots;
        profile.InventorySlotsRetrievedAt = freeSlots.HasValue ? DateTimeOffset.UtcNow : null;
    }

    public WorkflowService(Guid localPeer, Guid remotePeer, params SimulatedCharacter[] initialCharacters)
    {
        settings = new() { PeerId = localPeer, AllowRemoteControl = true };
        peer = new() { RemotePeerId = remotePeer };
        characters = initialCharacters.ToDictionary(character => character.Id);
        foreach (var character in initialCharacters)
            if (character.CurrentWorldId == 0) character.CurrentWorldId = character.HomeWorldId;
        plugin.Config.Characters = initialCharacters.Where(character => character.PeerId == localPeer).Select(Profile).ToList();
        RemoteRoster = new()
        {
            PeerId = remotePeer, Name = "Worker", ControlEnabled = true, ProtocolVersion = 5,
            Characters = initialCharacters.Where(character => character.PeerId == remotePeer).Select(Profile).ToList(),
        };
    }

    public void Tick()
    {
        if (Run is not { Paused: false, Step: not CoordinatorStep.Finished }) { UpdateCompletionHandoff(Environment.TickCount64, CompletionDispatchAllowed); return; }
        try
        {
            AdvanceCoordinator();
            if (Run is { Step: CoordinatorStep.Finished, CompletedNormally: true }) BeginCompletionHandoff();
            UpdateCompletionHandoff(Environment.TickCount64, CompletionDispatchAllowed);
        }
        catch (Exception exception) { Pause(exception.Message); }
    }

    public void RunUntil(Func<CoordinatorRun, bool> condition, int maximumTicks = 10000)
    {
        for (var tick = 0; tick < maximumTicks; tick++)
        {
            if (Run != null && condition(Run)) return;
            Tick();
            if (Run is { Paused: true } && !condition(Run))
                throw new InvalidOperationException($"Coordinator paused before checkpoint: {LastError}");
        }
        throw new TimeoutException($"Coordinator did not reach its test checkpoint. Step={Run?.Step}; error={error}");
    }

    public void RunToTerminal() => RunUntil(run => run.Step == CoordinatorStep.Finished || run.Paused);

    // Exercises pre-visit saved journals explicitly; new multi-item fixtures use StartJob.
    public void StartLegacyJob(SavedTransferJob job)
    {
        StartJob(job);
        Run!.VisitMode = false;
        Run.PreserveLegacyItemOrder = true;
        SaveRun();
    }

    public void SimulateCoordinatorRestart(bool interruptArmedReceiver = false)
    {
        CancelCompletionHandoff();
        Run = Decode<CoordinatorRun>(SavedJson);
        Run.Paused = true;
        error = string.Empty;
        resendAt = 0;
        if (interruptArmedReceiver && armedReceiver != null)
        {
            var character = characters[armedReceiver.Operation.CharacterId];
            var stock = character.Inventory(armedReceiver.Operation.ItemId, armedReceiver.Operation.HighQuality);
            durableResponses[armedReceiver.Id] = armedReceiver.TradeItems.Count != 0
                ? MultiItemTradeEvidence.Capture(armedReceiver, null, tradeBeforeItems[armedReceiver.Id], TradeCounts(armedReceiver, character))
                : new()
            {
                CommandId = armedReceiver.Id, Ambiguous = true,
                Unchanged = stock.Bags == armedBefore, BeforeQuantity = armedBefore,
                CurrentQuantity = stock.Bags, Error = "Receiver interrupted before a verified result.",
            };
            activeCommandsByPeer.Remove(character.PeerId);
            armedReceiver = null;
        }
        SaveRun();
    }

    public void PauseForTest(string reason = "Test pause") => Pause(reason);
    public void PumpCompletionForTest(long? now = null) => UpdateCompletionHandoff(now ?? Environment.TickCount64 + 2000, CompletionDispatchAllowed);
    public void ElapsePreparationRecoveryForTest(int milliseconds) => preparationRecoveryDeadline -= milliseconds;

    public void FailTradeForTest(WorkerCommandKind kind, string failure)
    {
        var pending = Run!.Pending.Single(command => command.Command.Kind == kind);
        Deliver(pending.PeerId, new() { CommandId = pending.Command.Id, Ambiguous = true, Error = failure });
    }

    private void RequireIdle()
    {
        if (Run is { Paused: false, Step: not CoordinatorStep.Finished }) throw new InvalidOperationException("A job is already running.");
    }

    private IEnumerable<(Guid PeerId, CharacterProfile Character)> AllCharacters() =>
        plugin.Config.Characters.Select(character => (Settings.PeerId, character))
            .Concat(RemoteRoster?.Characters.Select(character => (RemoteRoster.PeerId, character)) ?? []);

    private static T Decode<T>(string json) => JsonConvert.DeserializeObject<T>(json)
        ?? throw new InvalidDataException("Missing test payload.");
    private void SaveRun() => SavedJson = JsonConvert.SerializeObject(Run);
    private void EnsurePreviousReceiptSaved() { }
    private void Pause(string reason)
    {
        CancelCompletionHandoff();
        error = reason;
        if (Run != null) { Run.Paused = true; Run.Status = reason; SaveRun(); }
        StopTradeForTally();
    }

    private void StopTradeForTally()
    {
        foreach (var command in new[] { armedReceiver, deferredSender }.OfType<WorkerCommand>())
        {
            activeCommandsByPeer.Remove(commandOwners[command.Id]);
            StoppedTradeCommands.Add(command.Id);
            if (!durableResponses.ContainsKey(command.Id))
                durableResponses[command.Id] = new()
                {
                    CommandId = command.Id, Ambiguous = true,
                    Error = "Trade stopped after the coordinator requested pause.",
                };
        }
        armedReceiver = null;
        deferredSender = null;
    }

    private void Send<T>(string kind, T payload)
    {
        switch (kind)
        {
            case "command": HandleWorker((WorkerCommand)(object)payload!, peer.RemotePeerId!.Value); break;
            case "query": HandleQuery((Guid)(object)payload!, peer.RemotePeerId!.Value); break;
            case "resolve": ResolveWorker((ManualResolution)(object)payload!, peer.RemotePeerId!.Value); break;
            case "trade-tally": HandleTradeTally((TradeTallyRequest)(object)payload!, peer.RemotePeerId!.Value); break;
            case "trade-settle": HandleAutomaticTradeResolution((AutomaticTradeResolution)(object)payload!, peer.RemotePeerId!.Value); break;
            default: throw new InvalidOperationException($"Unexpected coordinator message: {kind}");
        }
    }

    private void HandleWorker(WorkerCommand command, Guid owner)
    {
        if (receivedCommands.ContainsKey(command.Id)) { HandleQuery(command.Id, owner); return; }
        if (activeCommandsByPeer.TryGetValue(owner, out var activeId))
            throw new InvalidOperationException($"Peer {owner} received {command.Operation.Kind}/{command.Id} while {activeId} was still active.");
        activeCommandsByPeer.Add(owner, command.Id);
        PeakActivePeerCount = Math.Max(PeakActivePeerCount, activeCommandsByPeer.Count);
        receivedCommands[command.Id] = Clone(command);
        commandOwners[command.Id] = owner;
        var character = characters[command.Operation.CharacterId];
        var stock = character.Inventory(command.Operation.ItemId, command.Operation.HighQuality);
        if (character.PeerId != owner) throw new InvalidOperationException("Command went to the wrong peer.");
        Trace.Add(new(command.Kind, command.Operation.Kind, character.Id, command.Operation.Quantity, character.Location,
            command.Operation.ItemId, command.Operation.HighQuality, command.Operation.Destination?.WorldId ?? 0, character.CurrentWorldId));

        if (command.Kind == WorkerCommandKind.Game)
        {
            if (DeferGameCommand?.Invoke(command) == true) deferredGameCommands.Add(command.Id, Clone(command));
            else ExecuteGame(command, owner);
            return;
        }

        if (command.Kind == WorkerCommandKind.EnableAutoRetainer)
        {
            AutoRetainerRequests[owner] = AutoRetainerRequests.GetValueOrDefault(owner) + 1;
            Deliver(owner, new() { CommandId = command.Id, Success = true });
            return;
        }
        if (command.Kind == WorkerCommandKind.PauseAutoRetainer)
        {
            AutoRetainerPauseRequests[owner] = AutoRetainerPauseRequests.GetValueOrDefault(owner) + 1;
            Deliver(owner, new() { CommandId = command.Id, Success = AutoRetainerPauseFailure == null, Error = AutoRetainerPauseFailure ?? "" });
            return;
        }
        if (loggedIn.GetValueOrDefault(owner) != character.Id) throw new InvalidOperationException("Trade ran on the wrong active character.");
        if (command.TradeItems.Count != 0)
        {
            HandleMixedTrade(command, owner, character);
            return;
        }
        if (command.Kind == WorkerCommandKind.PreviewBatch)
        {
            var quantity = Math.Min(command.Operation.Quantity, Math.Min(stock.Bags, checked(stock.StackSize * 5)));
            Deliver(owner, new() { CommandId = command.Id, Success = quantity != 0, Quantity = quantity });
            return;
        }
        if (character.Location != "meeting") throw new InvalidOperationException("Trade participant did not return to the meeting point.");
        tradeBeforeQuantities[command.Id] = stock.Bags;
        if (command.Kind == WorkerCommandKind.ReceiveBatch)
        {
            if (armedReceiver != null) throw new InvalidOperationException("A receiver was already armed.");
            armedReceiver = Clone(command); armedBefore = stock.Bags;
            AcceptResponse(owner, new() { CommandId = command.Id, Ready = true });
            return;
        }

        var arm = armedReceiver ?? throw new InvalidOperationException("The sender started without an armed receiver.");
        var receiver = characters[arm.Operation.CharacterId];
        var receiverStock = receiver.Inventory(arm.Operation.ItemId, arm.Operation.HighQuality);
        if (RejectNextSenderBeforeStart)
        {
            RejectNextSenderBeforeStart = false;
            // Starting the receiver was durable, but its interruption still needs operator review.
            Deliver(receiver.PeerId, new()
            {
                CommandId = arm.Id, Ambiguous = true, Unchanged = receiverStock.Bags == armedBefore,
                BeforeQuantity = armedBefore, CurrentQuantity = receiverStock.Bags,
                Error = "Receiver stopped without a verified trade result.",
            });
            Deliver(owner, new()
            {
                CommandId = command.Id, NeverStarted = true,
                Error = "Sender rejected the command before starting the game transaction.",
            });
            armedReceiver = null;
            return;
        }
        var amount = command.Operation.Quantity;
        if (arm.Operation.Quantity != amount || arm.Partner?.ContentId != character.Id
            || arm.Operation.ItemId != command.Operation.ItemId || arm.Operation.HighQuality != command.Operation.HighQuality
            || command.Partner?.ContentId != receiver.Id || loggedIn.GetValueOrDefault(receiver.PeerId) != receiver.Id
            || receiver.Location != "meeting" || receiver.CurrentWorldId != character.CurrentWorldId
            || stock.Bags < amount || receiver.CapacityFor(command.Operation.ItemId, command.Operation.HighQuality) < amount)
            throw new InvalidOperationException("The proposed trade cannot fit or does not match the armed partner.");
        if (DeferTradeCompletion) { deferredSender = Clone(command); return; }
        stock.Bags -= amount; receiverStock.Bags += amount;
        Trades.Add(new(character.Id, receiver.Id, amount, command.Id, arm.Id, command.Operation.ItemId, command.Operation.HighQuality, character.CurrentWorldId));
        Deliver(receiver.PeerId, new() { CommandId = arm.Id, Success = true, Quantity = amount });
        Deliver(owner, new() { CommandId = command.Id, Success = true, Quantity = amount });
        armedReceiver = null;
    }

    private void HandleMixedTrade(WorkerCommand command, Guid owner, SimulatedCharacter character)
    {
        var lines = command.TradeItems;
        if (lines.Any(line => line.ItemId == 0 || line.Quantity == 0)
            || lines.Select(line => new ItemKey(line.ItemId, line.HighQuality)).Distinct().Count() != lines.Count)
            throw new InvalidOperationException("Mixed commands require unique exact-item keys and positive quantities.");
        if (command.Kind == WorkerCommandKind.PreviewBatch)
        {
            var inventory = new List<InventoryStack>();
            foreach (var line in lines)
            {
                var stock = character.Inventory(line.ItemId, line.HighQuality);
                if (stock.StackSize == 0) throw new InvalidDataException("Simulated inventory has no stack size.");
                for (var left = stock.Bags; left > 0; left -= Math.Min(stock.StackSize, left))
                    inventory.Add(new(0, inventory.Count, line.ItemId, line.HighQuality,
                        Math.Min(stock.StackSize, left), stock.StackSize, true));
            }
            var preview = TradePlanner.PlanMixed(lines, inventory).Entries.GroupBy(entry => entry.Key)
                .Select(group => new TradeItemObservation { ItemId = group.Key.ItemId, HighQuality = group.Key.HighQuality,
                    Quantity = checked((uint)group.Sum(entry => (long)entry.Quantity)) }).ToList();
            Deliver(owner, new() { CommandId = command.Id, Success = preview.Count != 0, TradeItems = preview, Quantity = Total(preview) });
            return;
        }
        if (character.Location != "meeting") throw new InvalidOperationException("Mixed participant did not return to the meeting point.");
        tradeBeforeItems[command.Id] = ObserveTradeItems(command, character);
        if (command.Kind == WorkerCommandKind.ReceiveBatch)
        {
            if (armedReceiver != null) throw new InvalidOperationException("A receiver was already armed.");
            armedReceiver = Clone(command);
            AcceptResponse(owner, new() { CommandId = command.Id, Ready = true });
            return;
        }
        var arm = armedReceiver ?? throw new InvalidOperationException("Mixed sender started without an armed receiver.");
        CheckShopSend(command, TradeCounts(command, character));
        var receiver = characters[arm.Operation.CharacterId];
        if (RejectNextSenderBeforeStart)
        {
            RejectNextSenderBeforeStart = false;
            Deliver(receiver.PeerId, new() { CommandId = arm.Id, Ambiguous = true, Error = "Receiver stopped without a verified trade result." });
            Deliver(owner, new() { CommandId = command.Id, NeverStarted = true, Error = "Sender rejected before starting the mixed trade." });
            armedReceiver = null;
            return;
        }
        if (arm.Partner?.ContentId != character.Id || command.Partner?.ContentId != receiver.Id
            || loggedIn.GetValueOrDefault(receiver.PeerId) != receiver.Id || receiver.Location != "meeting"
            || receiver.CurrentWorldId != character.CurrentWorldId || arm.TradeItems.Count != lines.Count
            || arm.TradeItems.Any(expected => !lines.Any(line => line.ItemId == expected.ItemId
                && line.HighQuality == expected.HighQuality && line.Quantity == expected.Quantity))
            || lines.Any(line => character.Inventory(line.ItemId, line.HighQuality).Bags < line.Quantity)
            || !receiver.CanReceive(lines))
            throw new InvalidOperationException("The mixed trade cannot fit or does not match the armed partner and exact item vector.");
        if (lines.Sum(line => ((long)line.Quantity + character.Inventory(line.ItemId, line.HighQuality).StackSize - 1)
                / character.Inventory(line.ItemId, line.HighQuality).StackSize) > 5)
            throw new InvalidOperationException("The mixed trade exceeds five source stacks.");
        if (DeferTradeCompletion) { deferredSender = Clone(command); return; }
        foreach (var line in lines)
        {
            character.Inventory(line.ItemId, line.HighQuality).Bags -= line.Quantity;
            receiver.Inventory(line.ItemId, line.HighQuality).Bags += line.Quantity;
            Trades.Add(new(character.Id, receiver.Id, line.Quantity, command.Id, arm.Id, line.ItemId, line.HighQuality, character.CurrentWorldId));
        }
        MixedTrades.Add(new(character.Id, receiver.Id, command.Id, arm.Id, Clone(lines), character.CurrentWorldId));
        Deliver(receiver.PeerId, SuccessfulMixedResponse(arm, receiver));
        Deliver(owner, SuccessfulMixedResponse(command, character));
        armedReceiver = null;
    }

    private static uint Total(IEnumerable<TradeItemObservation> items) => checked((uint)items.Sum(item => (long)item.Quantity));

    private static List<TradeItemObservation> ObserveTradeItems(WorkerCommand command, SimulatedCharacter character) =>
        command.TradeItems.Select(line => new TradeItemObservation
        {
            ItemId = line.ItemId, HighQuality = line.HighQuality, Quantity = line.Quantity,
            BeforeQuantity = character.Inventory(line.ItemId, line.HighQuality).Bags,
            CurrentQuantity = character.Inventory(line.ItemId, line.HighQuality).Bags
        }).ToList();

    private WorkerResponse SuccessfulMixedResponse(WorkerCommand command, SimulatedCharacter character)
    {
        var items = ObserveTradeItems(command, character);
        foreach (var item in items)
            item.BeforeQuantity = tradeBeforeItems[command.Id].Single(before => before.ItemId == item.ItemId && before.HighQuality == item.HighQuality).BeforeQuantity;
        var result = new WorkerResponse { CommandId = command.Id, Success = true, Quantity = Total(items), TradeItems = items };
        if (Run?.Job.Definition.Id == command.JobId)
        {
            if (command.Kind == WorkerCommandKind.ReceiveBatch && !OmitSettlementSlots)
                result.SettledFreeBagSlots = character.FreeBagSlots;
            if (character.PeerId == Settings.PeerId)
                localSettlement = (command.Id, Environment.TickCount64, command.Kind == WorkerCommandKind.ReceiveBatch ? null : Run.Job.ItemDefinitions.ToDictionary(
                    item => new ItemKey(item.ItemId, item.HighQuality),
                    item => (ulong)character.Inventory(item.ItemId, item.HighQuality).Bags));
        }
        return result;
    }

    private static Dictionary<ItemKey, uint> TradeCounts(WorkerCommand command, SimulatedCharacter character) =>
        command.TradeItems.ToDictionary(line => new ItemKey(line.ItemId, line.HighQuality),
            line => character.Inventory(line.ItemId, line.HighQuality).Bags);

    private void ExecuteGame(WorkerCommand command, Guid owner)
    {
        var operation = command.Operation;
        var character = characters[operation.CharacterId];
        var stock = character.Inventory(operation.ItemId, operation.HighQuality);
        if (operation.Kind == GameOperationKind.Login) loggedIn[owner] = character.Id;
        else if (operation.Kind != GameOperationKind.ReadCachedInventory && loggedIn.GetValueOrDefault(owner) != character.Id)
            throw new InvalidOperationException("Operation ran on the wrong active character.");
        uint moved = 0;
        switch (operation.Kind)
        {
            case GameOperationKind.ArrangeSaddlebags:
                if ((ulong)stock.Bags + stock.Saddle != operation.CargoExpectedTotal) throw new InvalidOperationException("Cargo total changed.");
                for (var i = 0; i < 300 && stock.Saddle != operation.Quantity; i++)
                {
                    var packing = stock.Saddle < operation.Quantity;
                    var allowance = packing ? operation.Quantity - stock.Saddle : stock.Saddle - operation.Quantity;
                    var move = SaddlebagCargoPolicy.NextMove(character.CargoSlots(operation.ItemId, operation.HighQuality, !packing),
                        character.CargoSlots(operation.ItemId, operation.HighQuality, packing), operation.ItemId, operation.HighQuality, allowance);
                    if (move == null) break;
                    if (packing) { stock.Bags -= move.Quantity; stock.Saddle += move.Quantity; }
                    else { stock.Saddle -= move.Quantity; stock.Bags += move.Quantity; }
                }
                break;
            case GameOperationKind.ScanRetainers: character.Location = "home"; character.CurrentWorldId = character.HomeWorldId; break;
            case GameOperationKind.Withdraw:
                character.Location = "home";
                character.CurrentWorldId = character.HomeWorldId;
                moved = Math.Min(operation.Quantity, Math.Min(stock.RetainerTotal, character.CapacityFor(operation.ItemId, operation.HighQuality)));
                if (WithdrawMovementLimit is { } pickupLimit) moved = Math.Min(moved, pickupLimit);
                RemoveStored(stock, moved); stock.Bags += moved;
                break;
            case GameOperationKind.Deposit:
                character.Location = "home";
                character.CurrentWorldId = character.HomeWorldId;
                moved = Math.Min(operation.Quantity, Math.Min(stock.Bags, character.StorageSpace));
                if (DepositMovementLimit is { } limit) moved = Math.Min(moved, limit);
                stock.Bags -= moved;
                var firstRetainer = stock.Retainers.Keys.FirstOrDefault();
                if (firstRetainer == 0 && moved != 0) throw new InvalidOperationException("No retainer to deposit into.");
                if (moved != 0) stock.Retainers[firstRetainer] += moved;
                break;
            case GameOperationKind.TravelMeeting:
                if (operation.Destination == null) throw new InvalidOperationException("Travel destination omitted.");
                character.Location = "meeting";
                character.CurrentWorldId = operation.Destination.WorldId;
                break;
        }
        var result = Result(character, operation, moved);
        if (TransformResult != null) result = TransformResult(command, result);
        Deliver(owner, new()
        {
            CommandId = command.Id, Success = result.Success, Observation = result,
            Quantity = moved, Error = result.Error, Ambiguous = result.MovementUncertain,
        });
    }

    private void HandleQuery(Guid id, Guid owner)
    {
        if (commandOwners.TryGetValue(id, out var expected) && owner != expected)
            throw new InvalidOperationException("Query sent to the wrong worker.");
        if (deferredGameCommands.ContainsKey(id)) return;
        if (durableResponses.TryGetValue(id, out var response))
        {
            var command = receivedCommands[id];
            if (command.Kind == WorkerCommandKind.Game && command.Operation.Kind == GameOperationKind.ArrangeSaddlebags
                && response is not ({ Success: true } or { AutoReconciled: true } or { OperatorReviewed: true } or { NeverStarted: true }))
            {
                ExecuteGame(command, owner);
                return;
            }
            if (command.TradeItems.Count != 0 && command.Kind is WorkerCommandKind.SendBatch or WorkerCommandKind.ReceiveBatch
                && response is not ({ Success: true } or { OperatorReviewed: true } or { AutoReconciled: true } or { NeverStarted: true })
                && tradeBeforeItems.TryGetValue(id, out var baselines) && loggedIn.GetValueOrDefault(owner) == command.Operation.CharacterId)
            {
                response = MultiItemTradeEvidence.Capture(command, response, baselines, TradeCounts(command, characters[command.Operation.CharacterId]));
                durableResponses[id] = Clone(response);
            }
            if (command.Kind is WorkerCommandKind.SendBatch or WorkerCommandKind.ReceiveBatch
                && command.TradeItems.Count == 0
                && response is not ({ Success: true } or { OperatorReviewed: true } or { AutoReconciled: true } or { NeverStarted: true })
                && tradeBeforeQuantities.TryGetValue(id, out var before)
                && loggedIn.GetValueOrDefault(owner) == command.Operation.CharacterId)
            {
                response = TradeReconciliationEvidence.Capture(command, response, before,
                    characters[command.Operation.CharacterId].Inventory(command.Operation.ItemId, command.Operation.HighQuality).Bags);
                durableResponses[id] = Clone(response);
            }
            AcceptResponse(owner, Clone(response));
        }
        else if (armedReceiver?.Id == id) AcceptResponse(owner, new() { CommandId = id, Ready = true });
        else AcceptResponse(owner, new() { CommandId = id, Ambiguous = true, Error = "Unknown operation." });
    }

    private void ResolveWorker(ManualResolution resolution, Guid owner)
    {
        var command = receivedCommands[resolution.CommandId];
        var previous = durableResponses[resolution.CommandId];
        if (resolution.StorageVerifiedOnly)
        {
            if (resolution.Transferred || !StorageReconciliation.IsStorage(command))
                throw new InvalidOperationException("This command cannot be reviewed as storage.");
            if (StorageReconciliation.IsReviewed(previous)) { Deliver(owner, previous); return; }
            if (loggedIn.GetValueOrDefault(owner) != command.Operation.CharacterId)
                throw new InvalidOperationException("The original storage character must be logged in.");
            if (!StorageMenusClosed) throw new InvalidOperationException("Close storage and quantity menus before review.");
            var storageQuantity = characters[command.Operation.CharacterId].Inventory(command.Operation.ItemId, command.Operation.HighQuality).Bags;
            Deliver(owner, StorageReconciliation.Review(command, previous, storageQuantity));
            return;
        }
        var before = previous.BeforeQuantity ?? throw new InvalidOperationException("No pre-trade evidence.");
        var current = characters[command.Operation.CharacterId].Inventory(command.Operation.ItemId, command.Operation.HighQuality).Bags;
        if (!resolution.Transferred && before != current) throw new InvalidOperationException("The inventory is not unchanged.");
        Deliver(owner, new()
        {
            CommandId = resolution.CommandId, Success = resolution.Transferred, OperatorReviewed = true,
            Unchanged = !resolution.Transferred, Quantity = resolution.Transferred ? command.Operation.Quantity : 0,
            BeforeQuantity = before, CurrentQuantity = current,
        });
    }

    private void HandleTradeTally(TradeTallyRequest request, Guid owner)
    {
        var command = receivedCommands[request.CommandId];
        durableResponses.TryGetValue(request.CommandId, out var response);
        if (command.TradeItems.Count != 0)
        {
            if (response is not ({ Success: true } or { OperatorReviewed: true } or { AutoReconciled: true } or { NeverStarted: true }))
            {
                if (loggedIn.GetValueOrDefault(owner) != command.Operation.CharacterId
                    || !tradeBeforeItems.TryGetValue(request.CommandId, out var baselines))
                {
                    AcceptTradeTally(owner, new(request.CommandId, request.RoundId, false, false, null, "Original character or mixed starting inventories unavailable."));
                    return;
                }
                response = MultiItemTradeEvidence.Capture(command, response, baselines, TradeCounts(command, characters[command.Operation.CharacterId]));
                tradeItemTallies[request.CommandId] = (request.RoundId, Clone(response.TradeItems));
                durableResponses[request.CommandId] = Clone(response);
            }
            AcceptTradeTally(owner, new(request.CommandId, request.RoundId, true, false, Clone(response)));
            return;
        }
        if (response is not ({ Success: true } or { OperatorReviewed: true } or { AutoReconciled: true } or { NeverStarted: true }))
        {
            var current = characters[command.Operation.CharacterId].Inventory(command.Operation.ItemId, command.Operation.HighQuality).Bags;
            if (loggedIn.GetValueOrDefault(owner) != command.Operation.CharacterId)
            {
                AcceptTradeTally(owner, new(request.CommandId, request.RoundId, false, false, null, "Original character is not logged in."));
                return;
            }
            if (!tradeBeforeQuantities.TryGetValue(request.CommandId, out var before))
            {
                AcceptTradeTally(owner, new(request.CommandId, request.RoundId, false, false, null, "Missing starting inventory count."));
                return;
            }
            tradeTallies[request.CommandId] = (request.RoundId, current);
            response = TradeReconciliationEvidence.Capture(command, response, before, current);
            durableResponses[request.CommandId] = Clone(response);
        }
        AcceptTradeTally(owner, new(request.CommandId, request.RoundId, true, false, Clone(response)));
    }

    private void HandleAutomaticTradeResolution(AutomaticTradeResolution resolution, Guid owner)
    {
        var command = receivedCommands[resolution.CommandId];
        BeforeAutomaticResolution?.Invoke(command);
        if (command.TradeItems.Count != 0)
        {
            var itemTally = tradeItemTallies.GetValueOrDefault(resolution.CommandId);
            var mixedRecord = new WorkerRecord
            {
                Command = command, Response = durableResponses[resolution.CommandId],
                TradeBaselines = tradeBeforeItems[resolution.CommandId],
                TradeTallyRound = itemTally.Round, TradeTallyItems = itemTally.Items ?? [],
            };
            try
            {
                var response = MultiItemTradeEvidence.Settle(mixedRecord, resolution, TradeCounts(command, characters[command.Operation.CharacterId]));
                durableResponses[resolution.CommandId] = Clone(response);
                if (SuppressAutomaticResolutionReply?.Invoke(command) == true) return;
                AcceptAutomaticTradeResolution(owner, new(resolution.CommandId, resolution.RoundId, response));
            }
            catch (Exception exception) { AcceptAutomaticTradeResolution(owner, new(resolution.CommandId, resolution.RoundId, null, exception.Message)); }
            return;
        }
        var tally = tradeTallies.GetValueOrDefault(resolution.CommandId);
        var record = new WorkerRecord
        {
            Command = command, Response = durableResponses[resolution.CommandId],
            BeforeQuantity = tradeBeforeQuantities[resolution.CommandId],
            TradeTallyRound = tally.Round, TradeTallyCurrent = tally.Current,
        };
        try
        {
            var current = characters[command.Operation.CharacterId].Inventory(command.Operation.ItemId, command.Operation.HighQuality).Bags;
            var response = TradeReconciliationEvidence.Settle(record, resolution, current);
            durableResponses[resolution.CommandId] = Clone(response);
            if (SuppressAutomaticResolutionReply?.Invoke(command) == true) return;
            AcceptAutomaticTradeResolution(owner, new(resolution.CommandId, resolution.RoundId, response));
        }
        catch (Exception exception) { AcceptAutomaticTradeResolution(owner, new(resolution.CommandId, resolution.RoundId, null, exception.Message)); }
    }

    private void Deliver(Guid owner, WorkerResponse response)
    {
        if (activeCommandsByPeer.GetValueOrDefault(owner) == response.CommandId) activeCommandsByPeer.Remove(owner);
        durableResponses[response.CommandId] = Clone(response);
        if (SuppressInitialResponse?.Invoke(receivedCommands[response.CommandId]) == true) return;
        AcceptResponse(owner, response);
    }

    private static GameOperationResult Result(SimulatedCharacter character, GameOperation operation, uint moved)
    {
        var stock = character.Inventory(operation.ItemId, operation.HighQuality);
        if (operation.Kind == GameOperationKind.ReadCachedInventory)
            return new()
            {
                Id = operation.Id, Success = true, CharacterId = character.Id,
                CachedInventoryAvailable = character.CacheAvailable, RetainerRosterKnown = character.CacheAvailable,
                CacheRetrievedAt = character.CacheAvailable ? DateTimeOffset.UtcNow : null,
                BagQuantity = stock.Bags, BagCapacity = character.CapacityFor(operation.ItemId, operation.HighQuality), StackSize = stock.StackSize,
                FreeBagSlots = character.FreeBagSlots,
                Retainers = stock.Retainers.Select(pair => new RetainerInventorySnapshot(pair.Key, $"Retainer {pair.Key}", pair.Value, false)).ToList(),
                Error = character.CacheAvailable ? string.Empty : "No complete cached inventory is available.",
            };
        return new()
        {
            Id = operation.Id, Success = true, CharacterId = character.Id, BagQuantity = stock.Bags,
            CurrentWorldId = character.CurrentWorldId,
            BagCapacity = character.CapacityFor(operation.ItemId, operation.HighQuality), StackSize = stock.StackSize, MovedQuantity = moved,
            FreeBagSlots = character.FreeBagSlots,
            SaddlebagsAvailable = character.SaddleSlotLimit > 0 && (operation.UseSaddlebags || operation.Kind == GameOperationKind.ArrangeSaddlebags),
            SaddlebagQuantity = stock.Saddle,
            SaddlebagCapacity = character.SaddleCapacity(operation.ItemId, operation.HighQuality),
            FreeSaddlebagSlots = character.FreeSaddleSlots,
            RetainerRosterVerified = character.ScanVerified,
            Retainers = stock.Retainers.Select(pair => new RetainerInventorySnapshot(pair.Key, $"Retainer {pair.Key}", pair.Value, character.ScanVerified)).ToList(),
            ObservedAt = DateTimeOffset.UtcNow,
        };
    }

    private static void RemoveStored(SimulatedItemInventory character, uint amount)
    {
        foreach (var id in character.Retainers.Keys.ToArray())
        {
            var take = Math.Min(amount, character.Retainers[id]);
            character.Retainers[id] -= take; amount -= take;
            if (amount == 0) return;
        }
        if (amount != 0) throw new InvalidOperationException("Withdrawal overdrew stored inventory.");
    }

    private static CharacterProfile Profile(SimulatedCharacter character) => new()
    {
        ContentId = character.Id, Name = $"Character {character.Id}", World = character.WorldName,
        UseSaddlebags = character.SaddleSlotLimit > 0, SaddlebagFreeSlots = character.FreeSaddleSlots,
        InventoryFreeSlots = character.FreeBagSlots ?? Math.Min(140U, character.BagSpace), InventorySlotsRetrievedAt = DateTimeOffset.UtcNow
    };

    private sealed class HarnessPlugin
    {
        public void Record(string message) { }
        public HarnessConfig Config { get; } = new();
        public HarnessTrader Trader { get; } = new();
        public HarnessFuel Fuel { get; } = new();
        public HarnessFuelQueue FuelQueue { get; } = new();
        public HarnessFuelQueue Utilities { get; } = new();
    }
    private sealed class HarnessConfig { public List<CharacterProfile> Characters { get; set; } = []; }
    private sealed class HarnessTrader { public bool IsRunning => false; }
    private sealed class HarnessFuel { public bool Active => false; }
    private sealed class HarnessFuelQueue { public bool HasUnfinishedRun => false; }
    private sealed class HarnessExecutor { public bool IsBusy => false; }
    private sealed class HarnessPeer { public Guid? RemotePeerId { get; init; } }
}

public sealed class SimulatedCharacter : SimulatedItemInventory
{
    public required ulong Id { get; init; }
    public required Guid PeerId { get; init; }
    public uint HomeWorldId { get; init; } = 1;
    public string WorldName { get; init; } = "Home World";
    public uint CurrentWorldId { get; set; }
    public uint BagLimit { get; init; } = 999;
    public uint? BagSlotLimit { get; init; }
    public uint SaddleSlotLimit { get; init; }
    public uint FreeSaddleSlots => (uint)Math.Max(0, (long)SaddleSlotLimit - ItemInventories.Sum(i => ((long)i.Saddle + i.StackSize - 1) / i.StackSize));
    public uint SaddleCapacity(uint itemId, bool hq)
    {
        if (SaddleSlotLimit == 0) return 0;
        var stock = Inventory(itemId, hq); var partial = stock.Saddle % stock.StackSize;
        return FreeSaddleSlots * stock.StackSize + (partial == 0 ? 0 : stock.StackSize - partial);
    }
    public IEnumerable<CargoSlot> CargoSlots(uint itemId, bool hq, bool saddle)
    {
        var stock = Inventory(itemId, hq); var quantity = saddle ? stock.Saddle : stock.Bags;
        ushort index = 0;
        while (quantity > 0)
        {
            var amount = Math.Min(stock.StackSize, quantity); quantity -= amount;
            yield return new(saddle ? 4000U : 0U, index++, itemId, hq, amount, stock.StackSize, true);
        }
        var free = saddle ? FreeSaddleSlots : FreeBagSlots ?? BagSpace / stock.StackSize;
        for (uint i = 0; i < free; i++) yield return new(saddle ? 4000U : 0U, index++, 0, false, 0, 1, false);
    }
    public uint StorageLimit { get; init; } = 1_000_000;
    public bool ScanVerified { get; set; } = true;
    public bool CacheAvailable { get; set; } = true;
    public string Location { get; set; } = "home";
    public Dictionary<ItemKey, SimulatedItemInventory> OtherItems { get; } = [];
    public SimulatedItemInventory Inventory(uint itemId, bool highQuality = false)
    {
        if (itemId == 10155 && !highQuality) return this;
        var key = new ItemKey(itemId, highQuality);
        if (!OtherItems.TryGetValue(key, out var stock))
        {
            stock = new() { Retainers = Retainers.Keys.ToDictionary(id => id, _ => 0U) };
            OtherItems[key] = stock;
        }
        return stock;
    }
    // A shared quantity-capacity ceiling models competing item occupancy for coordinator tests.
    public uint BagSpace => (uint)Math.Max(0L, (long)BagLimit - Bags - OtherItems.Values.Sum(item => (long)item.Bags));
    public uint? FreeBagSlots => BagSlotLimit is { } limit ? checked((uint)Math.Max(0L, (long)limit - OccupiedBagSlots)) : null;
    public long OccupiedBagSlots => ItemInventories.Sum(item => ((long)item.Bags + item.StackSize - 1) / item.StackSize);
    private IEnumerable<SimulatedItemInventory> ItemInventories => new[] { (SimulatedItemInventory)this }.Concat(OtherItems.Values);
    public uint CapacityFor(uint itemId, bool highQuality)
    {
        if (FreeBagSlots is not { } slots) return BagSpace;
        var stock = Inventory(itemId, highQuality);
        var partial = stock.Bags % stock.StackSize;
        var available = (ulong)slots * stock.StackSize + (partial == 0 ? 0 : stock.StackSize - partial);
        return (uint)Math.Min(BagSpace, Math.Min(uint.MaxValue, available));
    }
    public bool CanReceive(IReadOnlyList<TradeLine> items)
    {
        if (items.Sum(item => (long)item.Quantity) > BagSpace) return false;
        if (BagSlotLimit is not { } slots) return true;
        var used = OccupiedBagSlots;
        foreach (var item in items)
        {
            var stock = Inventory(item.ItemId, item.HighQuality);
            used -= ((long)stock.Bags + stock.StackSize - 1) / stock.StackSize;
            used += ((long)stock.Bags + item.Quantity + stock.StackSize - 1) / stock.StackSize;
        }
        return used <= slots;
    }
    public uint StorageSpace => (uint)Math.Max(0L, (long)StorageLimit - RetainerTotal - OtherItems.Values.Sum(item => (long)item.RetainerTotal));
}

public class SimulatedItemInventory
{
    public uint Bags { get; set; }
    public uint Saddle { get; set; }
    public uint StackSize { get; init; } = 99;
    public Dictionary<ulong, uint> Retainers { get; init; } = [];
    public uint RetainerTotal => checked((uint)Retainers.Values.Aggregate(0UL, (sum, value) => sum + value));
    public ulong Total => (ulong)Bags + RetainerTotal;
}

public sealed record SimulatedCommandTrace(WorkerCommandKind Kind, GameOperationKind Operation, ulong CharacterId, uint Quantity, string StartLocation, uint ItemId, bool HighQuality, uint DestinationWorldId = 0, uint StartWorldId = 0);
public sealed record SimulatedTrade(ulong SenderId, ulong ReceiverId, uint Quantity, Guid SenderCommandId, Guid ReceiverCommandId, uint ItemId, bool HighQuality, uint WorldId = 0);
public sealed record SimulatedMixedTrade(ulong SenderId, ulong ReceiverId, Guid SenderCommandId, Guid ReceiverCommandId, List<TradeLine> Items, uint WorldId);
