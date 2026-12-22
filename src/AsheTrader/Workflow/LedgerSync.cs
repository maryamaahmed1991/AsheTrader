using AsheTrader.Core.Ledger;
using AsheTrader.Core.Networking;
using System.Text.Json;

namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    private sealed record LedgerRequest(long After);
    private sealed record LedgerHead(Guid Source, long Sequence);
    private Guid? ledgerConnection;
    private LedgerPageBuffer? ledgerBuffer;
    private readonly Queue<LedgerPage> ledgerPages = new();
    private long ledgerPoll, ledgerSend;
    private Task<string>? ledgerEncoding;
    private long ledgerEncodingSequence;
    private Task<LedgerBatch>? ledgerDecoding;
    internal string LedgerSyncStatus { get; private set; } = "Pair your own clients to share ledger history.";
    private void UpdateLedgerSync(long now)
    {
        if (friendOrder != null || !HasAcceptedConnection || !Connected || RemoteRoster is not { ProtocolVersion: >= 8 } || !plugin.Ledger.Ready)
        { ledgerConnection = null; ledgerBuffer = null; ledgerPages.Clear(); ledgerEncoding = null; ledgerDecoding = null; return; }
        try
        {
            if (ledgerConnection != connectionId)
            { ledgerConnection = connectionId; ledgerBuffer = null; ledgerPages.Clear(); ledgerEncoding = null; ledgerDecoding = null; ledgerPoll = 0; }
            if (ledgerDecoding is { IsCompleted: true } && !plugin.Ledger.Saving)
            {
                var batch = ledgerDecoding.GetAwaiter().GetResult();
                if (batch.Source != acceptedPeerId) throw new InvalidDataException("Wrong ledger owner.");
                // Saving remains true until the append completes and the sequence advances.
                // Request the next observation at that boundary, even for a long offline backlog.
                if (plugin.Ledger.Receive(batch)) { ledgerDecoding = null; ledgerPoll = now; }
            }
            if (ledgerEncoding is { IsCompleted: true })
            {
                var json = ledgerEncoding.GetAwaiter().GetResult(); ledgerEncoding = null;
                var count = (json.Length + 23_999) / 24_000;
                if (count > 1000) throw new InvalidDataException("Ledger observation exceeds its sync limit.");
                for (var part = 0; part < count; part++) ledgerPages.Enqueue(new(Settings.PeerId, ledgerEncodingSequence, part, count,
                    json.Substring(part * 24_000, Math.Min(24_000, json.Length - part * 24_000))));
            }
            if (now >= ledgerPoll && ledgerDecoding == null && !plugin.Ledger.Saving && peer.HasBackgroundCapacity)
            {
                var after = plugin.Ledger.Sequence(acceptedPeerId!.Value);
                ledgerBuffer = new(acceptedPeerId.Value, after + 1);
                Send("ledger-request", new LedgerRequest(after)); ledgerPoll = now + 120_000;
                LedgerSyncStatus = "Syncing private ledger history…";
            }
            if (ledgerPages.Count > 0 && now >= ledgerSend && CanSendCachePage("ledger-page", now) && ledgerPages.TryDequeue(out var page))
            { Send("ledger-page", page); ledgerSend = now + CachePageInterval(100); }
        }
        catch (Exception ex) { ledgerPoll = now + 30_000; ledgerBuffer = null; ledgerPages.Clear(); ledgerEncoding = null; ledgerDecoding = null; LedgerSyncStatus = "Ledger sync will retry: " + ex.Message; }
    }
    private bool ReceiveLedger(PeerMessage message)
    {
        if (!message.Kind.StartsWith("ledger-", StringComparison.Ordinal)) return false;
        if (friendOrder != null || !HasAcceptedConnection || RemoteRoster is not { ProtocolVersion: >= 8 } || !plugin.Ledger.Ready) return true;
        try
        {
            if (message.Kind == "ledger-request")
            {
                var request = Decode<LedgerRequest>(message.Payload);
                var current = plugin.Ledger.Sequence(Settings.PeerId);
                if (request.After < 0 || request.After > current) throw new InvalidDataException("Ledger histories disagree; the original source history is required.");
                ledgerPages.Clear(); ledgerEncoding = null;
                if (request.After == current) { Send("ledger-head", new LedgerHead(Settings.PeerId, current)); return true; }
                var batch = plugin.Ledger.Batch(request.After + 1)!;
                ledgerEncodingSequence = batch.Sequence;
                ledgerEncoding = Task.Run(() => JsonSerializer.Serialize(batch, LedgerArchive.Json));
            }
            else if (message.Kind == "ledger-page")
            {
                if (ledgerBuffer == null) return true;
                var page = Decode<LedgerPage>(message.Payload);
                var json = ledgerBuffer.Append(page); ledgerPoll = Environment.TickCount64 + 120_000;
                if (json == null) return true;
                ledgerDecoding = Task.Run(() =>
                {
                    var batch = JsonSerializer.Deserialize<LedgerBatch>(json, LedgerArchive.Json) ?? throw new InvalidDataException("Empty ledger batch.");
                    if (batch.Source != page.Source || batch.Sequence != page.Sequence) throw new InvalidDataException("Wrong ledger owner or sequence.");
                    return batch;
                });
                ledgerBuffer = null;
            }
            else if (message.Kind == "ledger-head")
            {
                var head = Decode<LedgerHead>(message.Payload);
                if (head.Source != acceptedPeerId || head.Sequence != plugin.Ledger.Sequence(head.Source)) throw new InvalidDataException("Ledger histories disagree.");
                ledgerBuffer = null; ledgerPoll = Environment.TickCount64 + 30_000;
                LedgerSyncStatus = $"Paired history synced at {DateTime.Now:t}. Offline history remains available.";
            }
        }
        catch (Exception ex) { ledgerBuffer = null; ledgerPages.Clear(); ledgerEncoding = null; ledgerDecoding = null; ledgerPoll = Environment.TickCount64 + 30_000; LedgerSyncStatus = "Ledger sync will retry: " + ex.Message; }
        return true;
    }
}
