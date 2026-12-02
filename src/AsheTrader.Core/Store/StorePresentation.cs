namespace AsheTrader.Core.Store;

/// <summary>Shared, conservative display rules. Readiness is advisory, never authority to trade.</summary>
public static class StorePresentation
{
    public static string Readiness(FriendSupplierStatus? status, DateTimeOffset now) => status == null || status.State == "unknown" ? "unknown"
        : status.SeenAt is not { } seen || now - seen > TimeSpan.FromSeconds(150) || seen > now.AddMinutes(1) ? "unreachable"
        : status.State is "ready" or "busy" or "disabled" ? status.State : "unknown";

    public static string ReadinessLabel(string state) => state switch
    {
        "ready" => "Ready for requests", "busy" => "Supplier busy", "disabled" => "Deliveries paused",
        "unreachable" => "Supplier not responding", _ => "Readiness unknown"
    };
    public static string ReadinessHint(string state) => state switch
    {
        "ready" => "Supplier recently reported it can accept work. Delivery starts when both clients are ready.",
        "busy" => "You can reserve stock now. Delivery waits for the supplier's current task to finish.",
        "disabled" => "You can reserve stock, but delivery waits until the owner allows deliveries again.",
        "unreachable" => "The supplier may be offline or disconnected. Reserved requests wait for it to return.",
        _ => "This supplier has not reported readiness. You can reserve stock; both clients must be ready to deliver."
    };
    public static bool MatchesItems(string name, string query) => query.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        is var terms && (terms.Length == 0 || terms.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase)));
}
