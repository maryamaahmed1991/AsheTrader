namespace AsheTrader.Core.Store;

/// <summary>Only an owned mannequin interaction may advance its greeting or narrator text.</summary>
public static class MannequinDialogue
{
    public static bool CanAdvance(bool expectedTarget, bool cutscene, bool blocked, string targetName, string? speaker,
        IReadOnlyList<string> allowedRetainers)
        => expectedTarget && !cutscene && !blocked && !string.IsNullOrWhiteSpace(targetName)
            && (string.IsNullOrWhiteSpace(speaker) || string.Equals(targetName.Trim(), speaker.Trim(), StringComparison.Ordinal)
                || allowedRetainers.Any(name => !string.IsNullOrWhiteSpace(name)
                    && string.Equals(name.Trim(), speaker.Trim(), StringComparison.Ordinal)));
}
