using AsheTrader.Core;
using AsheTrader.Core.Jobs;
using Newtonsoft.Json;

namespace AsheTrader.Workflow;

public sealed record RunPreviewItem(uint ItemId, bool HighQuality, ulong Quantity);
public sealed record RunPreviewRoute(ulong Provider, ulong? Relay, ulong Recipient, string World, string DataCenter,
    string Travel, string RelayReason, RunPreviewItem[] Items);
public sealed record RunPreviewResult(RunPreviewRoute[] Routes, string[] Notes, DateTimeOffset? RetrievedAt);

public static class RunPreviewBuilder
{
    public static RunPreviewResult Build(SavedTransferJob job, CoordinatorRun? run,
        IReadOnlyList<(Guid PeerId, CharacterProfile Character)> roster, IReadOnlyList<RouteWorld> worlds, Func<uint, uint> stackSize)
    {
        if (run == null || !run.DiscoveryOnly || run.Step != CoordinatorStep.Finished
            || JsonConvert.SerializeObject(job.ItemDefinitions) != JsonConvert.SerializeObject(run.Job.ItemDefinitions))
            return new([], ["Generate a fresh cached preview for this setup. No characters will log in or move."], null);
        var notes = new List<string>();
        var rows = new List<RunPreviewRoute>();
        var times = new List<DateTimeOffset>();
        var chosenRelays = new Dictionary<Guid, ulong>();
        foreach (var (original, index) in job.ItemDefinitions.Select((d, i) => (d, i)))
        {
            var completed = run.CompletedItems.FirstOrDefault(i => i.ItemIndex == index);
            var snapshots = completed?.Snapshots ?? (index == run.ActiveItemIndex ? run.Snapshots : []);
            var skipped = completed?.SkippedCharacters ?? (index == run.ActiveItemIndex ? run.SkippedCharacters : []);
            foreach (var reason in skipped.Values) notes.Add(reason);
            times.AddRange(snapshots.Values.Where(s => s.RetrievedAt.HasValue).Select(s => s.RetrievedAt!.Value));
            var definition = JsonConvert.DeserializeObject<TransferJobDefinition>(JsonConvert.SerializeObject(original))!;
            definition.Sources.RemoveAll(id => skipped.ContainsKey(id));
            definition.Recipients.RemoveAll(r => skipped.ContainsKey(r.CharacterId));
            definition.RelayCharacters.Clear();
            if (definition.Sources.Count == 0 || definition.Recipients.Count == 0)
            { notes.Add($"Item {original.ItemId}: no eligible cached providers or recipients."); continue; }
            try
            {
                var data = JsonConvert.DeserializeObject<Dictionary<ulong, JobCharacterSnapshot>>(JsonConvert.SerializeObject(snapshots))!;
                var funding = JobPlanner.PreviewFunding(definition, data.Values);
                var preferred = funding.Allocations.Select(a => data[a.SourceCharacterId]).DistinctBy(s => s.CharacterId)
                    .GroupBy(s => s.World, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.Key).FirstOrDefault() ?? "";
                var reasons = new Dictionary<ulong, string>();
                foreach (var sourcePeer in JobPlanner.RequiredRelaySourcePeers(definition, data.Values))
                {
                    var other = roster.Select(r => r.PeerId).Distinct().Single(p => p != sourcePeer);
                    var amount = funding.Allocations.Where(a => data[a.SourceCharacterId].PeerId == sourcePeer && data[a.RecipientCharacterId].PeerId == sourcePeer)
                        .Aggregate(0UL, (sum, a) => checked(sum + a.Quantity));
                    var candidates = AutomaticRelaySelector.Rank(other, roster, skipped.Keys, preferred, amount, stackSize(original.ItemId));
                    var relay = candidates.FirstOrDefault(c => c.ContentId == chosenRelays.GetValueOrDefault(other)) ?? candidates.FirstOrDefault()
                        ?? throw new InvalidOperationException("No relay has an AutoRetainer free-slot estimate on the other client.");
                    definition.RelayCharacters[other] = relay.ContentId; chosenRelays[other] = relay.ContentId;
                    data.TryAdd(relay.ContentId, new() { CharacterId = relay.ContentId, PeerId = other, Name = relay.Name, World = relay.World,
                        BagCapacity = (uint)Math.Min(uint.MaxValue, (ulong)AutomaticRelaySelector.CargoSlots(relay) * stackSize(original.ItemId)), Verification = InventoryVerification.Cached });
                    reasons[relay.ContentId] = $"Same-client transfer needs the other account as relay. Ranked by estimated loads, locality and capacity; {AutomaticRelaySelector.CargoSlots(relay):N0} cached free cargo slots. Collects until full before delivery.";
                }
                var plan = JobPlanner.PlanForVisits(definition, data.Values);
                var stops = CollectionRoutePlanner.Build(plan, data.Values, worlds, new Dictionary<ulong, uint>());
                foreach (var stop in stops)
                {
                    var allocation = plan.Allocations.Single(a => a.Id == stop.AllocationId);
                    var relay = allocation.Legs.Count > 1 ? (ulong?)allocation.Legs[0].ReceiverId : null;
                    var collector = data[relay ?? allocation.RecipientCharacterId];
                    var origin = worlds.FirstOrDefault(w => w.Name.Equals(collector.World, StringComparison.OrdinalIgnoreCase));
                    var destination = worlds.First(w => w.WorldId == stop.WorldId);
                    var travel = origin == null ? "Collector origin unknown" : origin.WorldId == destination.WorldId ? "Collection on home world"
                        : origin.DataCenterId == destination.DataCenterId ? $"World visit: {origin.Name} → {destination.Name}"
                        : $"DC travel: {origin.DataCenterName} → {destination.DataCenterName}";
                    if (relay.HasValue) travel += $" · relay delivers on {data[allocation.RecipientCharacterId].World}";
                    rows.Add(new(allocation.SourceCharacterId, relay, allocation.RecipientCharacterId, stop.WorldName, stop.DataCenterName,
                        travel, relay.HasValue ? reasons[relay.Value] : "Direct transfer between clients; no relay needed.", [new(original.ItemId, original.HighQuality, allocation.Quantity)]));
                }
                foreach (var shortage in plan.UnmetTargets) notes.Add($"Item {original.ItemId}: recipient {data[shortage.CharacterId].Name} is {shortage.Missing:N0} short in the cache.");
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidDataException)
            { notes.Add($"Item {original.ItemId}: {e.Message}"); }
        }
        return new(rows.GroupBy(r => (r.Provider, r.Relay, r.Recipient, r.World))
            .Select(g => g.First() with { Items = g.SelectMany(r => r.Items).ToArray() }).ToArray(), notes.Distinct().ToArray(), times.Count == 0 ? null : times.Min());
    }
}
