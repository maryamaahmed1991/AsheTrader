using AsheTrader.Core;
using AsheTrader.Core.Ui;
using AsheTrader.Core.Store;
using AsheTrader.Store;
using AsheTrader.Fuel;
using AsheTrader.Workflow;
using Dalamud.Interface.ImGuiNotification;

namespace AsheTrader;

internal sealed class ActivityService : IDisposable
{
    private readonly Plugin plugin;
    private readonly HashSet<string> initializedSources = [];
    private readonly Dictionary<Guid, (ActivityState State, DateTimeOffset At)> requestMilestones = [];
    private long nextUpdate;
    private long nextFlush;
    // Both history stores replace their read-only list after a successful archive.
    private IReadOnlyList<TradeReceipt>? observedTrades;
    private IReadOnlyList<FuelRunReceipt>? observedFuel;
    public ActivityTimeline Timeline { get; }
    public List<ActivityEntry> Current { get; } = [];
    public string Overall => Current.Any(e => e.State == ActivityState.Attention) ? "Needs attention"
        : Current.Any(e => e.State == ActivityState.Recovering) ? "Recovering"
        : Current.Any(e => e.State == ActivityState.Working) ? "Working"
        : Current.Any(e => e.State == ActivityState.Waiting) ? "Waiting"
        : Current.Any(e => e.State == ActivityState.Paused) ? "Paused" : "Idle";

    public ActivityService(Plugin plugin)
    {
        this.plugin = plugin;
        Timeline = new(Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "activity-timeline.json"));
    }

    private void Observe(ActivityEntry entry, bool live = false)
    {
        if (live) Current.Add(entry);
        if (!Timeline.Observe(entry) || !initializedSources.Contains(entry.Source)
            || !plugin.Config.Notifications.ShouldNotify(entry.State)) return;
        Plugin.Notifications.AddNotification(new Notification
        {
            Title = "Ashe's Trader · " + ActivityTimeline.Label(entry.State),
            Content = entry.Title + "\n" + entry.Detail,
            Type = entry.State is ActivityState.Attention or ActivityState.Shortfall ? NotificationType.Warning
                : entry.State == ActivityState.Completed ? NotificationType.Success : NotificationType.Info,
            InitialDuration = TimeSpan.FromSeconds(8),
        });
    }

    public void Update()
    {
        var tick = Environment.TickCount64;
        if (tick < nextUpdate) return;
        nextUpdate = tick + 1000;
        Current.Clear();
        var now = DateTimeOffset.UtcNow;
        var workflow = plugin.Workflow;
        if (workflow.Run is { Step: not CoordinatorStep.Finished } run)
        {
            var state = workflow.WaitingForPeer ? ActivityState.Waiting
                : !run.Paused && (run.TradeRecovery != null || run.Visit?.Recovering == true
                    || run.Pending.Any(p => p.StorageRecoveryRequested || p.CargoRecoveryAttempts > 0)) ? ActivityState.Recovering
                : run.Paused ? run.NeedsAttention ? ActivityState.Attention : ActivityState.Paused : ActivityState.Working;
            Observe(new("transfer:" + run.RunId, "Transfers", run.Job.Definition.Name, workflow.Status, state, now, 3, run.RunId.ToString()), true);
        }
        else if (workflow.WaitingForEndStop)
            Current.Add(new("ending", "Transfers", "Previous job ended", "Waiting for the other client to confirm its actions have stopped. No inventory reconciliation is required. Update both clients if this persists.", ActivityState.Waiting, now, 3));
        else if (workflow.WaitingForPeer)
            Current.Add(new("waiting", "Transfers", "Scheduled transfer", workflow.Status, ActivityState.Waiting, now, 3));
        else if (workflow.Busy || plugin.Trader.IsRunning)
            Current.Add(new("worker", "Transfers", "Paired transfer", workflow.Status, ActivityState.Working, now, 3));
        if (!ReferenceEquals(observedTrades, workflow.TradeHistory.Records))
        {
            foreach (var receipt in workflow.TradeHistory.Records.OrderBy(r => r.EndedAt))
                Observe(new("transfer:" + receipt.Id, "Transfers", receipt.Name, receipt.Detail,
                    receipt.Outcome == "Ended" ? ActivityState.Cancelled : receipt.Items.Any(i => i.Shortage > 0) || receipt.Outcome.Contains("skips") ? ActivityState.Shortfall : ActivityState.Completed,
                    receipt.EndedAt, 10, receipt.Id.ToString()));
            observedTrades = workflow.TradeHistory.Records;
        }
        initializedSources.Add("Transfers");

        if (plugin.FuelQueue.Run is { Finished: false } fuel)
        {
            var state = fuel.Paused ? fuel.NeedsAttention ? ActivityState.Attention : ActivityState.Paused : fuel.Stage is FuelQueueStage.RecoverDeposit or FuelQueueStage.RecoverPurchase
                ? ActivityState.Recovering : ActivityState.Working;
            Observe(new("fuel:" + fuel.Id, "Fuel", "Fuel run", fuel.Status, state, now, 4, fuel.Id.ToString()), true);
        }
        if (!ReferenceEquals(observedFuel, plugin.FuelQueue.History))
        {
            foreach (var receipt in plugin.FuelQueue.History.OrderBy(r => r.FinishedAtUtc))
                Observe(new("fuel:" + receipt.Id, "Fuel", "Fuel run",
                    $"{receipt.Purchased:N0} tanks purchased · {receipt.Deposited:N0} deposited",
                    receipt.EndedByUser ? ActivityState.Cancelled : receipt.Buyers.Any(b => b.Status is FuelQueueEntryStatus.Skipped or FuelQueueEntryStatus.StorageFull)
                        ? ActivityState.Shortfall : ActivityState.Completed, receipt.FinishedAtUtc, 4, receipt.Id.ToString()));
            observedFuel = plugin.FuelQueue.History;
        }
        initializedSources.Add("Fuel");

        if (plugin.Utilities.Run is { } utility)
        {
            var state = utility.Stage == Core.Utilities.UtilityStage.Finished
                ? utility.CompletedNormally ? ActivityState.Completed : ActivityState.Cancelled
                : utility.Paused ? ActivityState.Paused : ActivityState.Working;
            Observe(new("utility:" + utility.Id, "Utilities", "Saddlebag unlocks", utility.Status, state, now, 8), utility.Stage != Core.Utilities.UtilityStage.Finished);
        }
        initializedSources.Add("Utilities");
        if (plugin.Friends.Active is { } active)
        {
            var presentation = FriendDeliveryStatus.Read(plugin.Friends, workflow);
            Observe(new("request:" + active.Id, "Requests", "Delivery to " + active.Recipient.Name,
                presentation.Detail, presentation.State, now, 7, active.Id.ToString()), true);
        }
        foreach (var order in plugin.Friends.IncomingOrders.Concat(plugin.Friends.RequestedOrders).Concat(plugin.Billing.Activity).DistinctBy(o => o.Id))
        {
            if (order.Id == plugin.Friends.Active?.Id) continue;
            var state = order.State switch { "completed" => ActivityState.Completed, "cancelled" => ActivityState.Cancelled,
                "attention" or "failed" => ActivityState.Attention, "active" => ActivityState.Working, _ => ActivityState.Waiting };
            var previous = Timeline.Latest("request:" + order.Id);
            if (!requestMilestones.TryGetValue(order.Id, out var milestone))
                milestone = previous == null ? (state, order.CreatedAt) : (previous.State, previous.At);
            if (milestone.State != state) milestone = (state, now);
            requestMilestones[order.Id] = milestone;
            Observe(new("request:" + order.Id, "Requests", "Delivery to " + order.Recipient.Name,
                $"{order.Items.Length} item types · {order.State}", state, milestone.At, 7, order.Id.ToString()));
        }
        if (plugin.Friends.IncomingOrders.Length + plugin.Friends.RequestedOrders.Length + plugin.Billing.Activity.Length > 0) initializedSources.Add("Requests");

        foreach (var invoice in plugin.Billing.Invoices)
            Observe(new("invoice:" + invoice.Id, "Invoices", $"{invoice.FriendLabel} · {invoice.Total:N0} gil",
                invoice.Paid ? "Marked paid by the store owner." : $"{invoice.RequestIds.Length} deliveries invoiced · unpaid",
                invoice.Paid ? ActivityState.Completed : ActivityState.Invoice, invoice.PaidAt ?? invoice.CreatedAt, 7, invoice.Id.ToString()));
        if (plugin.Billing.Current) initializedSources.Add("Invoices");
        if (plugin.OwedInvoices.Snapshot is { } owed)
        {
            foreach (var invoice in owed.Items)
                Observe(new("owed:" + invoice.Id, "Owed invoices", $"{owed.StoreName} · {invoice.Total:N0} gil", invoice.PaymentStatus,
                    invoice.Paid ? ActivityState.Completed : invoice.CanTravel ? ActivityState.PaymentReady : ActivityState.Invoice,
                    invoice.Payment?.UpdatedAt ?? invoice.CreatedAt, 7, invoice.Id.ToString(), plugin.OwedInvoices.SelectedStoreUrl));
            initializedSources.Add("Owed invoices");
        }
        foreach (var listing in plugin.Billing.Listings)
            Observe(new("listing:" + listing.Id, "Mannequins", $"{listing.Profile.Label} · {listing.Amount:N0} gil", listing.Detail,
                listing.State switch { "created" => ActivityState.PaymentReady, "attention" => ActivityState.Attention,
                    "cancelled" => ActivityState.Cancelled, "active" => ActivityState.Working, _ => ActivityState.Waiting },
                listing.UpdatedAt, 7, listing.InvoiceId.ToString()));
        if (plugin.Billing.Current) initializedSources.Add("Mannequins");
        if (plugin.Listings.Busy || plugin.Listings.Paused)
            Current.Add(new("local-listing", "Mannequins", "Payment listing", plugin.Listings.Status,
                plugin.Listings.Paused ? ActivityState.Paused : ActivityState.Working, now, 7));
        if (tick >= nextFlush) { nextFlush = tick + 2000; Timeline.Flush(); }
    }

    public void Dispose() => Timeline.Flush();
}
