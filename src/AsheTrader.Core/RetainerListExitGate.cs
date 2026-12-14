namespace AsheTrader.Core;

public enum RetainerListExitDecision { Inactive, Wait, CloseList, Complete, Blocked, TimedOut }

/// <summary>Observed UI and service state; no native handles or callbacks are retained.</summary>
public readonly record struct RetainerListExitState
{
    public ulong ExpectedCharacterId { get; init; }
    public ulong CharacterId { get; init; }
    public uint TerritoryId { get; init; }
    public bool PlayerReady { get; init; }
    public bool ListVisible { get; init; }
    public bool ListReady { get; init; }
    public bool BellOccupied { get; init; }
    public bool RetainerMenu { get; init; }
    public bool RetainerInventory { get; init; }
    public bool TransferProgress { get; init; }
    public bool Talk { get; init; }
    public bool Numeric { get; init; }
    public bool Trade { get; init; }
    public bool Confirmation { get; init; }
    public bool Cutscene { get; init; }
    public bool AutoRetainerReady { get; init; }
    public bool AutoRetainerBusy { get; init; }
    public bool AutoRetainerMultiMode { get; init; }
    public bool LifestreamBusy { get; init; }
}

/// <summary>
/// Closes only a bare retainer list before an operation, then observes the bell exiting.
/// A CloseList decision consumes one attempt and must be dispatched immediately by the caller.
/// </summary>
public sealed class RetainerListExitGate
{
    public const int MaximumAttempts = 3;
    public const int RetryMilliseconds = 1000;
    public const int TimeoutMilliseconds = 20_000;
    public const int StableMilliseconds = 250;

    private long startedAt;
    private long? lastAttemptAt;
    private long? clearSince;
    private ulong characterId;
    private uint territoryId;
    private RetainerListExitDecision? terminal;

    public bool Started { get; private set; }
    public int Attempts { get; private set; }
    public string Reason { get; private set; } = string.Empty;

    public RetainerListExitDecision Observe(long now, RetainerListExitState state)
    {
        if (terminal.HasValue) return terminal.Value;
        if (!Started)
        {
            // Preserve the ordinary operation's checks and fast path when there is no list.
            if (!state.ListVisible) return Set(RetainerListExitDecision.Inactive, string.Empty);
            Started = true;
            startedAt = now;
        }

        if (state.RetainerMenu || state.RetainerInventory || state.TransferProgress || state.Talk
            || state.Numeric || state.Trade || state.Confirmation)
            return Stop(RetainerListExitDecision.Blocked,
                "Another retainer, trade, quantity, or confirmation window prevents closing the retainer list.");
        if (characterId != 0 && (state.CharacterId != characterId || state.TerritoryId != territoryId))
            return Stop(RetainerListExitDecision.Blocked,
                "The character or territory changed while closing the retainer list.");
        if (now - startedAt >= TimeoutMilliseconds)
            return Stop(RetainerListExitDecision.TimedOut,
                "The retainer list or summoning-bell interaction did not finish closing within twenty seconds.");
        if (!state.PlayerReady || state.CharacterId == 0 || state.TerritoryId == 0 || state.Cutscene)
            return Wait("Waiting for the character to be ready before closing the retainer list.");

        if (characterId == 0)
        {
            if (state.ExpectedCharacterId != 0 && state.CharacterId != state.ExpectedCharacterId)
                return Stop(RetainerListExitDecision.Blocked,
                    "The required character is not present to close the retainer list.");
            characterId = state.CharacterId;
            territoryId = state.TerritoryId;
        }

        if (!state.AutoRetainerReady || state.AutoRetainerBusy || state.AutoRetainerMultiMode || state.LifestreamBusy)
            return Wait("Waiting for AutoRetainer and Lifestream to be idle before closing the retainer list.");

        if (!state.ListVisible && !state.BellOccupied)
        {
            // The list may also close naturally while services settle, without any dispatch.
            clearSince ??= now;
            return now - clearSince.Value >= StableMilliseconds
                ? Stop(RetainerListExitDecision.Complete, "The retainer list and summoning-bell interaction are closed.")
                : Set(RetainerListExitDecision.Wait, "Waiting for the summoning-bell exit to settle.");
        }

        clearSince = null;
        if (!state.ListVisible || !state.ListReady)
            return Set(RetainerListExitDecision.Wait, "Waiting for the retainer list and summoning-bell interaction to settle.");
        if (Attempts >= MaximumAttempts)
            return Set(RetainerListExitDecision.Wait, "Waiting for the summoning bell to exit after closing the retainer list.");
        if (lastAttemptAt.HasValue && now - lastAttemptAt.Value < RetryMilliseconds)
            return Set(RetainerListExitDecision.Wait, "Waiting for the retainer list close request to finish.");

        Attempts++;
        lastAttemptAt = now;
        return Set(RetainerListExitDecision.CloseList, "Closing the existing retainer list.");
    }

    /// <summary>Exclude a caller-observed cutscene pause and require fresh stable exit observations.</summary>
    public void Suspend(long pausedMilliseconds)
    {
        if (pausedMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(pausedMilliseconds));
        if (!Started || terminal.HasValue) return;
        startedAt += pausedMilliseconds;
        if (lastAttemptAt.HasValue) lastAttemptAt += pausedMilliseconds;
        clearSince = null;
    }

    public void Reset()
    {
        Started = false;
        Attempts = 0;
        startedAt = 0;
        lastAttemptAt = clearSince = null;
        characterId = 0;
        territoryId = 0;
        terminal = null;
        Reason = string.Empty;
    }

    private RetainerListExitDecision Wait(string reason)
    {
        clearSince = null;
        return Set(RetainerListExitDecision.Wait, reason);
    }

    private RetainerListExitDecision Stop(RetainerListExitDecision decision, string reason)
    {
        terminal = decision;
        return Set(decision, reason);
    }

    private RetainerListExitDecision Set(RetainerListExitDecision decision, string reason)
    {
        Reason = reason;
        return decision;
    }
}
