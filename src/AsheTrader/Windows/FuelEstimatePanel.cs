using AsheTrader.Core;
using AsheTrader.Integrations;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace AsheTrader.Windows;

internal sealed partial class FuelPanel
{
    private sealed record EstimateView(FuelRunEstimate? Estimate, uint StackSize, string Error);
    private EstimateView? fuelEstimate;
    private int estimatePending;
    private long nextEstimate;
    private readonly Dictionary<(ulong Character, bool Retainers), (long Until, FuelStorageEstimate? Storage)> estimateStorage = [];

    private void DrawFuelEstimate(IReadOnlyList<FuelQueueEntry> preview)
    {
        if (Environment.TickCount64 >= nextEstimate && Interlocked.CompareExchange(ref estimatePending, 1, 0) == 0)
        {
            nextEstimate = Environment.TickCount64 + 1000;
            // A detached preview is cheap; the inventory IPC cache is read at most once per 30s
            // per selected buyer, on the framework thread, never inside rendering.
            var entries = preview.ToArray();
            plugin.QueueAction(() =>
            {
                try
                {
                    var cache = new AllaganToolsClient();
                    var storage = new Dictionary<ulong, FuelStorageEstimate>();
                    foreach (var entry in entries.Where(e => e.Status != FuelQueueEntryStatus.Skipped))
                    {
                        var key = (entry.CharacterId, entry.DepositToRetainers);
                        if (!estimateStorage.TryGetValue(key, out var cached) || cached.Until <= Environment.TickCount64)
                        {
                            FuelStorageEstimate? value = null;
                            if (cache.TryReadCharacter(entry.CharacterId, 10155, false, out var snapshot, out _, entry.DepositToRetainers) && snapshot != null)
                                value = new(snapshot.BagQuantity, snapshot.BagCapacity, snapshot.Retainers.Aggregate(0UL, (sum, r) => sum + r.AdditionalCapacity));
                            estimateStorage[key] = cached = (Environment.TickCount64 + 30_000, value);
                        }
                        if (cached.Storage != null) storage[entry.CharacterId] = cached.Storage;
                    }
                    var result = FuelRunEstimator.Calculate(entries, plugin.Config.Characters, storage);
                    var stack = Plugin.DataManager.GetExcelSheet<Item>().GetRow(10155).StackSize;
                    Volatile.Write(ref fuelEstimate, new(result, stack, ""));
                }
                catch (Exception) { Volatile.Write(ref fuelEstimate, new(null, 0, "Estimate unavailable; refresh setup and inventory caches.")); }
                finally { Interlocked.Exchange(ref estimatePending, 0); }
            });
        }
        var view = Volatile.Read(ref fuelEstimate);
        if (view == null) { TraderStyle.Loading("Estimating fuel…"); return; }
        if (view.Estimate is not { } estimate) { ImGui.TextDisabled(view.Error); return; }
        static string Tanks(ulong? amount) => amount?.ToString("N0") ?? "Unknown";
        string Stacks(ulong? amount) => amount.HasValue && view.StackSize > 0 ? ((decimal)amount.Value / view.StackSize).ToString("N1") : "?";
        var tanks = $"{Tanks(estimate.Purchase)} / {Tanks(estimate.CreditMaximum)} tanks";
        var stacks = $"({Stacks(estimate.Purchase)} / {Stacks(estimate.CreditMaximum)} stacks)";
        ImGui.TextColored(TraderStyle.Accent, tanks);
        if (ImGui.GetContentRegionAvail().X >= ImGui.CalcTextSize(tanks + "  " + stacks).X) ImGui.SameLine();
        ImGui.TextColored(TraderStyle.Muted, stacks);
        TraderStyle.HelpText("Estimated purchase / credit maximum",
            "Maximum: selected, configured FCs' cached credits at 100 credits per tank, after their reserves. Each shared FC balance is counted once.\n\n"
            + "Expected purchase also applies buyer targets, thresholds and cached room in bags and enabled retainers. Stack figures are equivalents, including partial stacks. Saddlebags are not used by fuel runs.\n\n"
            + $"Missing FC credit snapshots: {estimate.MissingCreditCompanies}. Missing buyer storage snapshots: {estimate.MissingStorageBuyers}. Inventory caches refresh here every 30 seconds. Skipped buyers are excluded. Actual purchases use live shop prices and capacity; this is a planning estimate, not a guarantee.");
    }
}
