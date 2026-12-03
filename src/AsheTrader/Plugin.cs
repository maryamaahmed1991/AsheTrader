using AsheTrader.Integrations;
using AsheTrader.Core;
using AsheTrader.Fuel;
using AsheTrader.Trading;
using AsheTrader.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using AsheTrader.Workflow;
using Dalamud.Game.Chat;

namespace AsheTrader;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] public static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] public static IClientState ClientState { get; private set; } = null!;
    [PluginService] public static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] public static IDataManager DataManager { get; private set; } = null!;
    [PluginService] public static IAetheryteList AetheryteList { get; private set; } = null!;
    [PluginService] public static IFramework Framework { get; private set; } = null!;
    [PluginService] public static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] public static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] public static IGameGui GameGui { get; private set; } = null!;
    [PluginService] public static ICondition Condition { get; private set; } = null!;
    [PluginService] public static IPluginLog Log { get; private set; } = null!;
    [PluginService] public static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] public static ITextureProvider TextureProvider { get; private set; } = null!;

    [PluginService] public static INotificationManager Notifications { get; private set; } = null!;
    internal ActivityService ActivityFeed { get; private set; } = null!;
    internal Ledger.LedgerService Ledger { get; private set; } = null!;

    public Configuration Config { get; private set; }
    internal MascotArt Mascot { get; } = new();
    public TradeRunner Trader { get; }
    internal AutoRetainerClient AutoRetainer { get; }
    internal CompletionHandoffService CompletionHandoff { get; }
    internal LifestreamClient Lifestream { get; }
    public FuelRunner Fuel { get; }
    public FuelQueueService FuelQueue { get; }
    internal FuelAccessService FuelAccess { get; }
    public WorkflowService Workflow { get; }
    public Utilities.UtilityService Utilities { get; }
    internal Store.MannequinListingService Listings { get; }
    internal Store.BillingService Billing { get; }
    internal Store.OwedInvoiceService OwedInvoices { get; }
    internal Store.StoreService Store { get; }
    internal Store.FriendTransferService Friends { get; }
    public string SettingsError { get; private set; } = string.Empty;
    public Queue<string> Activity { get; } = new();
    private readonly WindowSystem windows = new("AsheTrader");
    private readonly MainWindow mainWindow;
    private string lastStatus = string.Empty;
    private string lastFuelStatus = string.Empty;
    private string lastFuelQueueStatus = string.Empty;
    private string lastWorkflowStatus = string.Empty;
    private long nextArCheck;
    private readonly SettingsFileStore settings;
    private readonly Core.Networking.ClientIdentityLease clientLease;
    private bool settingsReadable = true;
    private bool disposed;

    public Plugin()
    {
        settings = new SettingsFileStore(Path.Combine(PluginInterface.ConfigDirectory.FullName, "settings.json"));
        Config = LoadSettings();
        clientLease = new(Core.Networking.LocalClientDirectory.DefaultDirectory,
            PluginInterface.ConfigDirectory.FullName, Config.Workflow.PeerId);
        try
        {
            Trader = new TradeRunner();
            AutoRetainer = new AutoRetainerClient(PluginInterface, Framework, Log);
            Lifestream = new LifestreamClient();
            Fuel = new FuelRunner();
            Workflow = new WorkflowService(this);
            FuelAccess = new FuelAccessService(this);
            FuelQueue = new FuelQueueService(this);
            Utilities = new Utilities.UtilityService(this);
            CompletionHandoff = new(this);
            Store = new Store.StoreService(this);
            Friends = new Store.FriendTransferService(this);
            Billing = new Store.BillingService(this);
            OwedInvoices = new Store.OwedInvoiceService(this);
            Listings = new Store.MannequinListingService(this);
            ActivityFeed = new(this);
            Ledger = new(this);
            Trader.Diagnostic = Workflow.RecordTradeDiagnostic;
            Fuel.Diagnostic = message => Workflow.RecordDiagnostic("fuel purchase " + message);
            Save();
            mainWindow = new MainWindow(this) { IsOpen = Config.OpenOnLoad };
            windows.AddWindow(mainWindow);
            CommandManager.AddHandler("/ashetrader", new CommandInfo(OnCommand)
            { HelpMessage = "Open Ashe's Trader. Use /ashetrader stop to stop the current run." });
            PluginInterface.UiBuilder.Draw += windows.Draw;
            PluginInterface.UiBuilder.OpenMainUi += Open;
            PluginInterface.UiBuilder.OpenConfigUi += Open;
            Framework.Update += Update;
            ClientState.Logout += OnLogout;
            ChatGui.LogMessage += OnLogMessage;
            Record("Loaded. Unpaused friend requests recover automatically; other saved jobs remain paused.");
        }
        catch { clientLease.Dispose(); throw; }
    }

    private Configuration LoadSettings()
    {
        try
        {
            var json = settings.Load();
            var loaded = json == null ? new Configuration() : JsonConvert.DeserializeObject<Configuration>(json)
                ?? throw new InvalidDataException("Settings were empty.");
            loaded.Normalize();
            settingsReadable = true;
            return loaded;
        }
        catch (Exception ex)
        {
            settingsReadable = false;
            SettingsError = $"Settings could not be read and will not be overwritten: {ex.Message}";
            Log.Error(ex, "Settings load failed");
            return new Configuration();
        }
    }

    public void Save()
    {
        if (!settingsReadable) return;
        if (settings.TrySave(JsonConvert.SerializeObject(Config, Formatting.Indented), out var error))
        {
            SettingsError = string.Empty;
            return;
        }
        Config = LoadSettings();
        SettingsError = error + " Latest settings were reloaded; reapply your last edit.";
    }

    public void ReloadSettings()
    {
        SettingsError = string.Empty;
        Config = LoadSettings();
    }

    public void StopAll() { Listings.Stop(); CompletionHandoff.Cancel(); Utilities.Pause(); FuelQueue.Pause(); Trader.Stop(); Fuel.Stop(); Workflow.Pause("Paused by user."); Friends.Pause(); }
    public void Open() => mainWindow.IsOpen = true;
    public void Record(string message)
    {
        Workflow.RecordActivity(message);
        Activity.Enqueue($"{DateTime.Now:HH:mm:ss}  {message}");
        while (Activity.Count > 100) Activity.Dequeue();
        Log.Information(message);
    }

    public void QueueAction(Action action)
    {
        // UI and framework callbacks must never race native game state.
        _ = Framework.RunOnFrameworkThread(() =>
        {
            if (disposed) return;
            try { action(); }
            catch (Exception ex) { Record($"Stopped: {ex.Message}"); StopAll(); Log.Error(ex, "Operation failed"); }
        });
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("stop", StringComparison.OrdinalIgnoreCase)) QueueAction(StopAll);
        else Open();
    }

    private void OnLogMessage(ILogMessage message)
    {
        // Copy only this specific game-generated FC purchase error. No chat is retained,
        // and no native calls or retry actions run from the log-message hook.
        if (message.LogMessageId == 4167) Fuel.SignalInventoryRejection();
    }

    private void Update(IFramework framework)
    {
        try
        {
            if ((Trader.IsRunning || Fuel.Active) && Environment.TickCount64 >= nextArCheck)
            {
                nextArCheck = Environment.TickCount64 + 1000;
                var ar = AutoRetainer.GetStatus();
                if (ar.Ready && (ar.Busy != false || ar.MultiModeEnabled != false))
                { StopAll(); Record("Stopped because AutoRetainer resumed or its idle state could not be verified."); }
            }
            FuelAccess.Update();
            Trader.Update();
            Fuel.Update();
            FuelQueue.Update();
            Utilities.Update();
            Workflow.Update();
            CompletionHandoff.Update();
            Friends.Update();
            Listings.Update();
        }
        catch (Exception ex) { StopAll(); Record($"Operation stopped: {ex.Message}"); Log.Error(ex, "Runner update failed"); }
        // Catalogue failures never interrupt gameplay automation, and credentials never enter diagnostics.
        Billing.Update();
        OwedInvoices.Update();
        try { Store.Update(); } catch { Log.Warning("Private catalogue update failed; gameplay is unaffected."); }
        try { ActivityFeed.Update(); } catch (Exception ex) { Log.Warning(ex, "Activity overview could not update; gameplay is unaffected."); }
        Ledger.Update();
        if (lastStatus != Trader.Status) { lastStatus = Trader.Status; Record(lastStatus); }
        if (lastFuelStatus != Fuel.Status) { lastFuelStatus = Fuel.Status; Record(lastFuelStatus); }
        if (lastFuelQueueStatus != FuelQueue.Status) { lastFuelQueueStatus = FuelQueue.Status; Record(lastFuelQueueStatus); }
        if (lastWorkflowStatus != Workflow.Status) { lastWorkflowStatus = Workflow.Status; Record(lastWorkflowStatus); }
    }

    private void OnLogout(int type, int code)
    {
        Trader.Stop();
        if (Listings.ExpectsLogout || Utilities.ExpectsLogout) return;
        if (Listings.Busy) Listings.Stop();
        Utilities.Pause("Unexpected logout; utility queue paused.");
        if (!FuelQueue.ExpectsLogout)
        {
            FuelQueue.Pause("Unexpected logout; fuel queue paused.");
            Fuel.Stop();
            if (Workflow.Busy && !Workflow.ExpectsLogout) Workflow.Pause("Unexpected logout; job paused.");
        }
    }

    public void Dispose()
    {
        disposed = true;
        Framework.Update -= Update;
        ClientState.Logout -= OnLogout;
        ChatGui.LogMessage -= OnLogMessage;
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= Open;
        PluginInterface.UiBuilder.OpenConfigUi -= Open;
        CommandManager.RemoveHandler("/ashetrader");
        ActivityFeed.Dispose();
        Ledger.Dispose();
        Trader.Dispose();
        FuelQueue.Shutdown();
        Utilities.Shutdown();
        Workflow.Dispose();
        Listings.Dispose();
        Billing.Dispose();
        OwedInvoices.Dispose();
        Store.Dispose();
        Friends.Dispose();
        Fuel.Stop();
        windows.RemoveAllWindows();
        mainWindow.Dispose();
        clientLease.Dispose();
    }
}
