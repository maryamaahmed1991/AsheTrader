using System.Text;

namespace AsheTrader.Store;

internal sealed partial class MannequinListingService
{
    private readonly Queue<string> listingTrace = new();

    private void TraceListing(string message)
    {
        listingTrace.Enqueue($"{DateTimeOffset.UtcNow:O} {message}");
        while (listingTrace.Count > 100) listingTrace.Dequeue();
        Plugin.Log.Information("[Mannequin] " + message);
    }

    private string BuildDiagnosticSnapshot()
    {
        var text = new StringBuilder();
        text.AppendLine($"Ashe's Trader mannequin diagnostics v{typeof(Plugin).Assembly.GetName().Version}; format 2; captured={DateTimeOffset.UtcNow:O}");
        text.AppendLine("This PC only. Includes character/retainer identifiers and mannequin UI; excludes credentials and chat.");
        text.AppendLine($"PC={plugin.Config.Workflow.PeerId}; loggedIn={Plugin.ClientState.IsLoggedIn}; character={Plugin.PlayerState.ContentId}; player={Plugin.ObjectTable.LocalPlayer?.Name.TextValue}");
        text.AppendLine($"Mannequin service: {Status}");
        text.AppendLine($"stage={stage}; stageElapsedMs={(stage == Stage.Idle ? 0 : Environment.TickCount64 - stageStarted)}; paused={journal.Paused}; healthy={healthy}; pending={pending?.Status}; available={Available}; publisherConnected={plugin.Store.Publisher != null}; submissionIssued={journal.SubmissionIssued}; applyIssued={journal.ApplyIssued}; paymentCountBefore={before}");
        if (journal.Task is { } task)
        {
            var p = journal.SelectedPayment ?? task.Profile;
            text.AppendLine($"Listing={task.Id}; invoice={task.InvoiceId}; result={journal.Result}; detail={journal.Detail}");
            text.AppendLine($"Seller={p.CharacterName}@{p.World}; character={p.CharacterId}; assignedPC={p.PeerId}; retainer={p.RetainerName}; item={p.ItemId}; HQ={p.HighQuality}; amount={task.Amount}");
            text.AppendLine($"Payment patterns={task.Profile.PaymentPatterns ?? "exact item"}; selectedSlot={journal.SelectedSlot}; searchSlotIndex={paymentSlotIndex}; candidateCount={paymentCandidates.Length}");
        }
        if (registration is { } r) text.AppendLine($"Registration: {r.Stage}; seller={r.Profile.CharacterName}@{r.Profile.World}; character={r.Profile.CharacterId}; target={r.Target}; retainer={r.Verified.RetainerName}");
        text.AppendLine("Cached shared queue (may be older than local state):");
        foreach (var cached in plugin.Billing.Listings.OrderByDescending(x => x.CreatedAt).Take(10))
            text.AppendLine($"listing={cached.Id}; state={cached.State}; assignedHere={cached.Profile.PeerId == plugin.Config.Workflow.PeerId}; seller={cached.Profile.CharacterName}@{cached.Profile.World}; detail={cached.Detail}");
        text.AppendLine(NativeMannequin.Diagnostics());
        return text.ToString();
    }
}
