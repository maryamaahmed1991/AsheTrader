namespace AsheTrader.Core.Ui;

/// <summary>Local presentation state only. Never contains credentials or starts game work.</summary>
public sealed class WorkspacePreferences
{
    public int Page { get; set; } = 1;
    public int TransferPage { get; set; } = 1;
    public int ConnectionPage { get; set; }
    public int ConnectionSection { get; set; }
    public int PreferencesView { get; set; }
    public int ManualView { get; set; }
    public int InvoiceView { get; set; }
    public int FuelPage { get; set; }
    public int StorePage { get; set; } = -1;
    public int StorePeopleView { get; set; }
    public int StockView { get; set; }
    public int StockFilter { get; set; }
    public string StockSearch { get; set; } = "";
    public string ProviderSearch { get; set; } = "";
    public int ProviderFilter { get; set; }
    public HashSet<string> CollapsedProviderWorlds { get; set; } = [];
    public int InvoiceSide { get; set; } = -1;
    public string InvoiceStoreUrl { get; set; } = "";
    public int Accent { get; set; } = 3;
    public bool DarkMode { get; set; }
    public int TextSize { get; set; } = 1; // Comfortable by default; local presentation only.
    public bool HighContrast { get; set; }
    public ConnectionSetupProgress ConnectionSetup { get; set; } = new();

    public void Normalize()
    {
        ConnectionSetup ??= new();
        ConnectionSetup.Normalize();
        if (!WorkspaceNavigation.IsPage(Page)) Page = 1;
        if (!WorkspaceNavigation.IsTransfer(TransferPage)) TransferPage = 1;
        if (ConnectionPage is not (0 or 12)) ConnectionPage = 0;
        ConnectionSection = Math.Clamp(ConnectionSection, 0, 3);
        PreferencesView = Math.Clamp(PreferencesView, 0, 2);
        ManualView = Math.Clamp(ManualView, 0, 1);
        InvoiceView = Math.Clamp(InvoiceView, 0, 2);
        FuelPage = Math.Clamp(FuelPage, 0, 3);
        StorePage = Math.Clamp(StorePage, -1, 4);
        StorePeopleView = Math.Clamp(StorePeopleView, 0, 3);
        StockView = Math.Clamp(StockView, 0, 2);
        StockFilter = Math.Clamp(StockFilter, 0, 2);
        StockSearch ??= "";
        ProviderSearch ??= "";
        ProviderFilter = Math.Clamp(ProviderFilter, 0, 2);
        CollapsedProviderWorlds ??= [];
        InvoiceSide = Math.Clamp(InvoiceSide, -1, 1);
        Accent = Math.Clamp(Accent, 0, 4);
        TextSize = Math.Clamp(TextSize, 0, 2);
    }
}

public sealed record WorkspaceRoute(int Id, string Area, string Title, string Detail, string Keywords);

public static class WorkspaceNavigation
{
    public static readonly WorkspaceRoute[] Routes =
    [
        new(1, "Transfers", "Jobs", "Choose items, providers and recipients", "plan create trade items providers"),
        new(2, "Transfers", "Review & run", "Review and start a saved job", "start launch preview"),
        new(3, "Transfers", "Activity", "Current progress and recovery", "resume pause diagnostics logs"),
        new(9, "Transfers", "Schedules", "Automatic one-time and recurring runs", "time daily weekly automation"),
        new(10, "Transfers", "History", "Past trades and detailed receipts", "past trades completed results"),
        new(11, "Transfers", "Manual trade", "Send or receive a saved item list", "advanced manual target arm receive"),
        new(6, "Inventory", "Item search", "Find stock across your characters", "search saved lists retainers saddlebags"),
        new(7, "Stores", "Stores", "Shop, supply and share with friends", "friends stock catalogue publish invitations requests"),
        new(4, "Fuel", "Fuel", "Buyers, destinations and fuel runs", "credits houses caretaker workshop history"),
        new(8, "Utilities", "Utilities", "Character tasks and unlock queues", "saddlebag quest questionable"),
        new(0, "Connections", "PCs & plugins", "Pair PCs and check integrations", "connection pairing trusted devices dependencies"),
        new(12, "Connections", "Characters", "Import and manage your roster", "profiles autoretainer account"),
        new(13, "Timeline", "Timeline", "Activity across your tasks", "history unattended notifications recovery progress"),
        new(14, "Ledger", "Ledger", "Daily and monthly gil, items and treasures", "accounting balances growth salvage saved lists"),
        new(5, "Settings", "Settings", "Appearance and local preferences", "theme accent contrast illustrations log advanced"),
    ];
    public static readonly string[] TransferTabs = ["Jobs", "Review & run", "Activity", "Schedules", "History", "Manual"];
    public static readonly int[] TransferPages = [1, 2, 3, 9, 10, 11];
    public static bool IsTransfer(int page) => page is 1 or 2 or 3 or 9 or 10 or 11;
    public static bool IsPage(int page) => page is >= 0 and <= 14;
    public static WorkspaceRoute Get(int page) => Array.Find(Routes, r => r.Id == page) ?? Routes[0];
    public static bool Matches(WorkspaceRoute route, string query)
    {
        var term = query.Trim();
        return term.Length == 0 || route.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
            || route.Area.Contains(term, StringComparison.OrdinalIgnoreCase) || route.Keywords.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}
