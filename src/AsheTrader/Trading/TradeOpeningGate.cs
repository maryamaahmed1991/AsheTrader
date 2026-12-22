namespace AsheTrader.Trading;

internal enum TradeOpeningDecision { Wait, Request, Exhausted }

/// <summary>Retries only an unacknowledged opening request, never an offer or completed batch.</summary>
internal sealed class TradeOpeningGate
{
    internal const int StableReadyMilliseconds = 500;
    internal const int RetryMilliseconds = 3000;
    internal const int MaximumRequests = 3;
    internal const float MeetingArrivalRadius = 1f;
    internal const float RequestDistance = 2.5f;
    private long? readySince;
    private long? lastRequestAt;
    private long? warmSince;
    private long? lastSample;
    public int Requests { get; private set; }
    public bool Acknowledged { get; private set; }

    public void Reset()
    {
        readySince = lastRequestAt = null;
        warmSince = lastSample = null;
        Requests = 0;
        Acknowledged = false;
    }

    // Read-only samples while awaiting the peer's next ready reply. This path
    // cannot request a trade or carry an acknowledgement into a new batch.
    public void SampleBetweenBatches(long now, bool ready)
    {
        if (!ready || lastSample is not { } previous || now - previous is < 0 or > 125)
            warmSince = null;
        if (ready) warmSince ??= now;
        lastSample = now;
    }

    public void BeginOpening(long now, bool samePair)
    {
        var since = samePair && lastSample is { } latest && now - latest is >= 0 and <= 125
            ? warmSince : null;
        Reset();
        readySince = since;
    }

    public TradeOpeningDecision Observe(long now, bool ready, bool acknowledged)
    {
        if (acknowledged) Acknowledged = true;
        if (Acknowledged || !ready) { readySince = null; return TradeOpeningDecision.Wait; }
        readySince ??= now;
        if (now - readySince < StableReadyMilliseconds
            || lastRequestAt.HasValue && now - lastRequestAt.Value < RetryMilliseconds)
            return TradeOpeningDecision.Wait;
        return Requests >= MaximumRequests ? TradeOpeningDecision.Exhausted : TradeOpeningDecision.Request;
    }

    public void RecordRequest(long now)
    {
        if (Observe(now, true, false) != TradeOpeningDecision.Request)
            throw new InvalidOperationException("A trade opening request is not ready.");
        Requests++;
        lastRequestAt = now;
        readySince = null;
    }
}
