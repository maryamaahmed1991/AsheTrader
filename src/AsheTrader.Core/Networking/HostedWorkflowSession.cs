using AsheTrader.Core.Store;

namespace AsheTrader.Core.Networking;

/// <summary>One in-flight exchange, ordered acknowledgements and bounded, traffic-aware polling.</summary>
internal sealed class HostedWorkflowSession : IDisposable
{
    private readonly object gate = new();
    private readonly Queue<PeerMessage> incoming = new(), outgoing = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly Func<long, PeerMessage[], CancellationToken, Task<FriendExchange>> exchange;
    private readonly IDisposable? resource;
    private long lastSuccess, after, lastRoundTrip, maxRoundTrip, exchanges, failures, prioritySends;
    private int consecutiveFailures;
    private bool closed;
    private string recoveryFailure = "";
    public string RecoveryFailure {get {lock(gate)return recoveryFailure;}}
    public Guid Connection { get; } = Guid.NewGuid();
    public Guid Remote { get; }
    internal Task Completion { get; }
    public bool Connected { get { lock (gate) return !closed && lastSuccess != 0 && Environment.TickCount64 - lastSuccess < 15000; } }
    public string Status => Connected ? "Connected for the friend delivery over HTTPS." : "Waiting for the friend delivery connection…";
    public string Diagnostics
    {
        get
        {
            lock (gate)
                return $"transport=HTTPS; activePollMs=250; idlePollMs=500; prioritySends={prioritySends}; roundTripMs={lastRoundTrip}; maxRoundTripMs={maxRoundTrip}; exchanges={exchanges}; failures={failures}; consecutiveFailures={consecutiveFailures}; outgoing={outgoing.Count}; incoming={incoming.Count}";
        }
    }

    public HostedWorkflowSession(StoreAccess access, Guid order, Guid remote)
    {
        var api = new FriendTransferApi();
        resource = api;
        exchange = (cursor, messages, ct) => api.Exchange(access, order, cursor, messages, ct);
        Remote = remote;
        Completion = Pump();
    }

    internal HostedWorkflowSession(Func<long, PeerMessage[], CancellationToken, Task<FriendExchange>> exchange)
    {
        this.exchange = exchange;
        Completion = Pump();
    }

    public void Send(PeerMessage message, Guid? expected)
    {
        lock (gate)
        {
            if (closed || expected.HasValue && expected != Connection) throw new InvalidOperationException("Friend connection changed.");
            if (outgoing.Count >= 128) throw new InvalidOperationException("Friend delivery connection is not keeping up.");
            outgoing.Enqueue(message);
            // A heartbeat can ride the next scheduled poll. Work and replies should leave now.
            if (Priority(message) && wake.CurrentCount == 0) wake.Release();
        }
    }

    public bool Receive(out PeerMessage message, Guid? expected)
    {
        lock (gate)
        {
            message = null!;
            return !closed && (!expected.HasValue || expected == Connection) && incoming.TryDequeue(out message!);
        }
    }

    private const int Interval = 250;
    internal static bool Priority(PeerMessage message) => message.Kind is not ("heartbeat" or "device-ready");
    internal static int PollDelay(long elapsed, bool active) => (int)Math.Max(0, (active ? Interval : 500L) - elapsed);
    internal static int RetryDelay(int failures) => 1000 << Math.Clamp(failures - 1, 0, 3);

    // Let two urgent sends use upcoming polling slots. Keep one slot in reserve for a reply
    // when polling without messages. A sustained burst still consumes one slot per 250 ms,
    // leaving headroom for other transfer calls under the shared 600/minute IP limit.
    internal sealed class ExchangeBudget
    {
        private long next;
        public void Started(long now) => next = Math.Max(next, now) + Interval;
        public int Delay(long now, bool priority) => (int)Math.Max(0, next - now - (priority ? 2 : 1) * Interval);
    }

    private async Task Pump()
    {
        long activeUntil = 0;
        var budget = new ExchangeBudget();
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var started = Environment.TickCount64;
                PeerMessage[] sending;
                long cursor;
                lock (gate)
                {
                    wake.Wait(0);
                    sending = outgoing.Take(24).ToArray();
                    if (outgoing.Count > sending.Length) wake.Release();
                    cursor = after;
                    budget.Started(started);
                }
                var failed = false;
                try
                {
                    var result = await exchange(cursor, sending, lifetime.Token).ConfigureAwait(false);
                    if (result.Messages == null || result.Messages.Length > 32) throw new InvalidDataException("Invalid delivery mailbox.");
                    lock (gate)
                    {
                        if (incoming.Count + result.Messages.Length > 128) throw new InvalidDataException("Delivery receive queue is full.");
                        // Validate the whole response before advancing the acknowledgement cursor.
                        var next = after;
                        foreach (var envelope in result.Messages)
                        {
                            if (envelope == null || envelope.Sequence <= next || envelope.Message?.Payload == null || envelope.Message.Payload.Length > 100000)
                                throw new InvalidDataException("Invalid delivery message.");
                            next = envelope.Sequence;
                        }
                        foreach (var envelope in result.Messages) incoming.Enqueue(envelope.Message);
                        after = next;
                        foreach (var _ in sending) outgoing.Dequeue();
                        lastSuccess = Environment.TickCount64;
                        consecutiveFailures = 0;
                        recoveryFailure = "";
                        if (sending.Length > 0 || result.Messages.Length > 0) activeUntil = lastSuccess + 2000;
                    }
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { break; }
                catch(Exception ex)
                {
                    // Retain identical message IDs for the server's idempotent retry. Never log payloads or credentials.
                    lock (gate)
                    {
                        failures++; consecutiveFailures = Math.Min(30, consecutiveFailures + 1);
                        if(ex.Data["StoreHttpStatus"] is 401 or 403) recoveryFailure="Delivery access was denied. Check the store invitation and delivery permissions.";
                        else if(ex is InvalidDataException) recoveryFailure="The delivery mailbox returned invalid data. Preserve diagnostics before continuing.";
                    }
                    failed = true;
                }
                lock (gate)
                {
                    lastRoundTrip = Environment.TickCount64 - started;
                    maxRoundTrip = Math.Max(maxRoundTrip, lastRoundTrip);
                    exchanges++;
                }
                if (failed)
                {
                    await Task.Delay(RetryDelay(consecutiveFailures), lifetime.Token).ConfigureAwait(false);
                    continue; // Queued sends cannot bypass failure backoff.
                }
                var now = Environment.TickCount64;
                var poll = Math.Max(PollDelay(now - started, now < activeUntil), budget.Delay(now, false));
                // Also catch work queued while the previous HTTP request was in flight.
                if (await wake.WaitAsync(poll, lifetime.Token).ConfigureAwait(false))
                {
                    await Task.Delay(budget.Delay(Environment.TickCount64, true), lifetime.Token).ConfigureAwait(false);
                    lock (gate) prioritySends++;
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            lock (gate) { closed = true; resource?.Dispose(); lifetime.Dispose(); wake.Dispose(); }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            lifetime.Cancel();
        }
    }
}
