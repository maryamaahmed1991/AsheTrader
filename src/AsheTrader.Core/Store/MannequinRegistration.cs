namespace AsheTrader.Core.Store;

public static class MannequinRegistration
{
    // A name visible in the sale settings is not enough: it must belong to this seller.
    public static string? AssignedRetainer(IEnumerable<string> settings, IEnumerable<string> ownedRetainers)
    {
        var visible = settings.Select(s => s.Trim()).ToHashSet(StringComparer.Ordinal);
        var matches = ownedRetainers.Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim()).Distinct(StringComparer.Ordinal).Where(visible.Contains).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}
