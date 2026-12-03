using System.Numerics;
using AsheTrader.Core;
using AsheTrader.Core.Ui;
using AsheTrader.Fuel;
using AsheTrader.Integrations;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface.Windowing;
using Lumina.Excel.Sheets;

namespace AsheTrader.Windows;

public sealed class MainWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private readonly TimelinePanel timelinePanel;
    private readonly LedgerPanel ledgerPanel;
    private readonly WorkflowPanel workflowPanel;
    private readonly ItemSearchPanel itemSearchPanel;
    private readonly FuelPanel fuelPanel;
    private readonly StorePanel storePanel;
    private readonly UtilitiesPanel utilitiesPanel;
    private Guid selectedList;
    private string search = string.Empty;
    private string importStatus = "Import AutoRetainer's known characters to start assigning accounts.";
    private uint selectedItem;
    private int quantity = 999;
    private bool highQuality;
    private string error = string.Empty;
    private List<(uint Id, string Name)>? catalog;
    private int selectedPage;
    private TraderStyle.ThemeScope? theme;
    private readonly TraderFonts fonts;
    private IDisposable? bodyFont;
    private readonly WorkspaceShell shell = new();
    private readonly System.Action headerActions;
    private readonly System.Action headerNavigation;
    private string characterFilter = "";
    private int manualView;
    private int preferencesView;
    private static readonly string[] ManualViews = ["Send items", "Receive items"];
    private static readonly string[] PreferenceViews = ["Appearance", "Behavior", "Local messages"];
    private int characterPage;
    private int characterSort;
    private string cachedCharacterFilter = "";
    private int cachedCharacterSort;
    private long charactersAfter;
    private CharacterProfile[] characterRows = [];
    private static readonly string[] CharacterSorts = ["World, then name", "Name", "Account label"];
    private static readonly string Version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "";
    private static readonly string[] PageHelp =
    [
        "Choose Separate PCs for LAN connections or Same PC for multiple game instances. Local instances need separate Dalamud configuration folders. Start a local coordinator, copy its pairing key to the worker and select it by name, or use a trusted invitation. Both modes reconnect automatically after pairing. Friend store access is separate.",
        "Choose + New job, then add recipients and the items each one needs. Your PCs handle providers, relays and retainer storage; you decide who gets what.",
        "Review the recipient assignments and route before starting. Both PCs must be ready for live transfers. You can queue a job to wait for a trusted PC; saved jobs need you to resume them after a plugin reload.",
        "Follow the current step and confirmed deliveries here. Resume tallies inventories before continuing. If something stops unexpectedly, use Copy diagnostics on the affected PC and include the other PC's report if it was involved.",
        "Select buyers, choose a same-world destination, then start the fuel queue. Automatic selects an eligible registered supplier for each character. Your selected credit reserve is preserved, and purchased tanks can be deposited into retainers. Each PC runs its own queue.",
        "Customize appearance and local preferences here. Manual trades are under Transfers; character profiles are under Connections. Automatic jobs lock conflicting controls while unfinished.",
        "Search comma-separated names such as coke, ceruleum, sap; partial names work too. Your last search and sort order are remembered on this PC. Save list creates a named shortcut; choose one from Saved searches to run it again, or use Edit list to rename, update or delete it. Select a result to see its characters and retainers. Counts use Allagan Tools caches, including the paired PC when available; shared FC and housing storage are excluded.",
        "Shop combines browsing and requesting items. My stock holds providers, items and publishing. People & PCs separates friends, supplying clients and store connections. Activity shows incoming deliveries and your requests. Draft changes do not affect published stock until you publish again. Both games need to be running for deliveries.",
        "Choose characters and start the saddlebag unlock queue. AutoRetainer logs in each character; Questionable runs only My Feisty Little Chocobo. Completed and ineligible characters are skipped with a reason. Your existing Questionable priorities are preserved. Saved queues wait for Resume after reload.",
        "Create schedules on the coordinator. Both games must be running and paired, with worker control enabled. Each schedule copies the saved job. AR Multi is paused on both PCs before work, then enabled after normal completion, including shortages. Explicit stops and errors pause schedules; Resume schedules enables future starts. Interrupted jobs still require Resume in Activity. Daily and weekly times follow the saved time zone; a spring clock gap moves to the first valid minute and a repeated autumn time runs once at the later occurrence.",
        "Receipts are stored locally on the coordinator after a transfer completes or is safely ended. Final-delivery totals exclude relay hops. Expand a receipt for item, recipient, retainer pickup/deposit and movement details. Copy detailed receipt exports its recorded facts, including character identifiers. Earlier runs that have already been replaced cannot be reconstructed.",
    ];

    public MainWindow(Plugin plugin) : base("Ashe's Trader###AsheTraderMain")
    {
        this.plugin = plugin;
        headerActions = DrawPageActions;
        headerNavigation = DrawHeaderNavigation;
        fonts = new(Plugin.PluginInterface.UiBuilder.FontAtlas);
        TraderStyle.PushHeadingFont = fonts.PushHeading;
        TraderStyle.PushTitleFont = fonts.PushTitle;
        TraderStyle.PushDisplayFont = fonts.PushDisplay;
        timelinePanel = new(plugin);
        ledgerPanel = new(plugin);
        selectedPage = plugin.Config.Ui.Page;
        preferencesView = plugin.Config.Ui.PreferencesView;
        manualView = plugin.Config.Ui.ManualView;
        workflowPanel = new WorkflowPanel(plugin);
        itemSearchPanel = new ItemSearchPanel(plugin);
        fuelPanel = new FuelPanel(plugin);
        storePanel = new StorePanel(plugin);
        utilitiesPanel = new UtilitiesPanel(plugin);
        Size = new Vector2(1240, 860);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(880, 620), MaximumSize = new Vector2(float.MaxValue) };
        Flags |= ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
    }

    public override void PreDraw()
    {
        fonts.Select(plugin.Config.Ui.TextSize);
        bodyFont = fonts.PushBody();
        theme = TraderStyle.Theme(plugin.Config.Ui.Accent, plugin.Config.Ui.HighContrast, plugin.Config.Ui.DarkMode, plugin.Config.Ui.TextSize);
    }

    public void Dispose()
    {
        TraderStyle.PushHeadingFont = null;
        TraderStyle.PushTitleFont = null;
        TraderStyle.PushDisplayFont = null;
        fonts.Dispose();
    }

    public override void PostDraw()
    {
        theme?.Dispose();
        theme = null;
        bodyFont?.Dispose();
        bodyFont = null;
    }

    public override void Draw()
    {
        var oldPage = selectedPage;
        TraderStyle.SurfaceShadow(ImGui.GetCursorScreenPos(), new(ImGui.GetContentRegionAvail().X, TraderStyle.Px(56)));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, TraderStyle.Surface);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(TraderStyle.Px(12), TraderStyle.Px(10)));
        if (ImGui.BeginChild("Navigation", new Vector2(0, TraderStyle.Px(56)), true,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysUseWindowPadding))
        {
            plugin.Config.Ui.Page = selectedPage;
            selectedPage = shell.Navigation(plugin.Config.Ui, plugin.Workflow.Connected, plugin.ActivityFeed.Overall, Version);
        }
        ImGui.EndChild(); ImGui.PopStyleVar(); ImGui.PopStyleColor();
        if (ImGui.BeginChild("Workspace", new Vector2(0, 0), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            DrawPageHeader();
            if (plugin.Trader.IsRunning) UiTone.Status(plugin.Trader.Status);
            if (plugin.Fuel.Active) UiTone.Status(plugin.Fuel.Status);
            if (!string.IsNullOrEmpty(plugin.SettingsError)) UiTone.Wrapped(UiTone.Error, plugin.SettingsError);
            if (!string.IsNullOrEmpty(error))
            { UiTone.Wrapped(UiTone.Error, error); if (TraderStyle.SmallAction("Dismiss message")) error = string.Empty; }
            if (selectedPage is 0 or 12)
            {
                if (workflowPanel.DrawConnectionSetupEntry()) selectedPage = 0;
            }
            if (selectedPage <= 3) selectedPage = workflowPanel.Draw(selectedPage);
            else if (selectedPage == 13) { if (timelinePanel.Draw() is { } entry) OpenTimelineEntry(entry); }
            else if (selectedPage == 14) ledgerPanel.Draw();
            else if (selectedPage == 6) itemSearchPanel.Draw();
            else if (selectedPage == 7) storePanel.Draw();
            else if (selectedPage == 8) utilitiesPanel.Draw();
            else if (selectedPage == 9) workflowPanel.DrawSchedules();
            else if (selectedPage == 10) workflowPanel.DrawPastTrades();
            else if (selectedPage == 4) fuelPanel.Draw();
            else
            {
                ImGui.PushID(selectedPage);
                if (ImGui.BeginChild("ToolsContent", new Vector2(0, 0)))
                {
                    var locked = (plugin.Workflow.Busy || plugin.Listings.Busy) || plugin.Workflow.Run is { Step: not Workflow.CoordinatorStep.Finished }
                        || plugin.FuelQueue.HasUnfinishedRun || plugin.Utilities.HasUnfinishedRun;
                    if (selectedPage == 5) DrawPreferences();
                    else
                    {
                        if (locked) UiTone.Wrapped(UiTone.Warning, "Finish or end the current run to edit these settings.");
                        ImGui.BeginDisabled(locked);
                        if (selectedPage == 12) DrawCharacters(); else DrawTradeLists();
                        ImGui.EndDisabled();
                    }
                }
                ImGui.EndChild(); ImGui.PopID();
            }
        }
        ImGui.EndChild();
        selectedPage = shell.Palette(selectedPage);
        if (oldPage != selectedPage)
        {
            plugin.Config.Ui.Page = selectedPage;
            if (WorkspaceNavigation.IsTransfer(selectedPage)) plugin.Config.Ui.TransferPage = selectedPage;
            if (selectedPage is 0 or 12) plugin.Config.Ui.ConnectionPage = selectedPage;
            plugin.Save();
        }
    }
    private void OpenTimelineEntry(ActivityEntry entry)
    {
        selectedPage = entry.Page;
        if (entry.Page == 7) storePanel.OpenTimelineEntry(entry);
        if (entry.Page == 10 && Guid.TryParse(entry.Target, out var receipt)) workflowPanel.OpenReceipt(receipt);
        if (entry.Page == 4) { plugin.Config.Ui.FuelPage = plugin.FuelQueue.Active ? 2 : 3; fuelPanel.OpenTimeline(); }
    }
    private static readonly string[] ConnectionTabs = ["PCs & plugins", "Characters"];
    private void DrawPageHeader()
    {
        var route = WorkspaceNavigation.Get(selectedPage);
        var width = WorkspaceNavigation.IsTransfer(selectedPage) ? TraderStyle.TabsWidth(WorkspaceNavigation.TransferTabs)
            : selectedPage switch
            {
                14 => ledgerPanel.PeriodSelectorWidth,
                7 => storePanel.HeaderNavigationWidth,
                4 => fuelPanel.HeaderNavigationWidth,
                5 => TraderStyle.TabsWidth(PreferenceViews),
                0 or 12 when !workflowPanel.ConnectionWizardVisible => TraderStyle.TabsWidth(ConnectionTabs),
                _ => 0,
            };
        var icon = selectedPage switch { 14 => UiIcon.Receipt, 6 => UiIcon.Search, 7 => UiIcon.Store, 4 => UiIcon.Fuel, 8 => UiIcon.Tools, 0 or 12 => UiIcon.Clients, 5 => UiIcon.Settings, _ => UiIcon.Transfer };
        var actionsWidth = TraderStyle.Px(28) + ImGui.GetStyle().ItemSpacing.X + Math.Max(TraderStyle.Px(112), ImGui.CalcTextSize("Stop all").X + TraderStyle.Px(48));
        TraderStyle.PageHeader(route.Area, icon, route.Detail, actionsWidth, headerActions, width, width > 0 ? headerNavigation : null);
    }
    private void DrawHeaderNavigation()
    {
        if (WorkspaceNavigation.IsTransfer(selectedPage))
        {
            var tab = Array.IndexOf(WorkspaceNavigation.TransferPages, selectedPage);
            if (TraderStyle.Tabs("TransferViews", WorkspaceNavigation.TransferTabs, ref tab, bottomSpacing: false)) selectedPage = WorkspaceNavigation.TransferPages[tab];
        }
        else if (selectedPage == 14) ledgerPanel.DrawPeriodSelector();
        else if (selectedPage == 7) storePanel.DrawHeaderNavigation();
        else if (selectedPage == 4) fuelPanel.DrawHeaderNavigation();
        else if (selectedPage == 5)
        {
            if (TraderStyle.Tabs("PreferenceViews", PreferenceViews, ref preferencesView, bottomSpacing: false))
            { plugin.Config.Ui.PreferencesView = preferencesView; plugin.Save(); }
        }
        else if (selectedPage is 0 or 12)
        {
            var tab = selectedPage == 12 ? 1 : 0;
            if (TraderStyle.Tabs("ConnectionViews", ConnectionTabs, ref tab, bottomSpacing: false)) selectedPage = tab == 1 ? 12 : 0;
        }
    }
    private void DrawPageActions()
    {
        var route = WorkspaceNavigation.Get(selectedPage);
        var helpIndex = selectedPage is 11 or 12 or 14 ? 5 : selectedPage;
        var pose = selectedPage switch { 0 => MascotPose.Welcome, 1 or 2 => MascotPose.Parcel, 4 => MascotPose.Fuel, 7 => MascotPose.Coin, _ => MascotPose.Cozy };
        var top = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(top + TraderStyle.Px(4));
        MascotGuide.HelpButton("PageHelp", () => plugin.Mascot.Get(pose), route.Title, selectedPage == 14 ? LedgerPanel.Help : selectedPage == 13 ? "A local timeline of task milestones. Select a row to inspect it and open its workspace. Notifications are optional; shared events appear when their store data refreshes." : PageHelp[helpIndex], plugin.Config.ShowMascotIllustrations);
        ImGui.SameLine(); ImGui.SetCursorPosY(top);
        ImGui.BeginDisabled(!plugin.Trader.IsRunning && !plugin.Fuel.Active && !(plugin.Workflow.Busy || plugin.Listings.Busy) && !plugin.FuelQueue.Active && !plugin.Utilities.Active);
        if (TraderStyle.DangerButton("Stop all", new(-1, 32))) plugin.QueueAction(plugin.StopAll);
        ImGui.EndDisabled();
        TraderStyle.Tooltip("Immediately stop actions on this PC and pause the paired workflow. Saved progress is retained.");
    }
    private void DrawPreferences()
    {
        if (preferencesView == 0)
        {
            TraderStyle.Appearance(plugin.Config.Ui, plugin.Save);
            var showArt = plugin.Config.ShowMascotIllustrations;
            if (TraderStyle.Toggle("Illustrations in help popups", ref showArt)) { plugin.Config.ShowMascotIllustrations = showArt; plugin.Save(); }
            TraderStyle.Help("HelpPreview", "Contextual help", "The i buttons explain the current task. Illustrations only appear in help, keeping the workspace focused.");
        }
        else if (preferencesView == 1)
        {
            TraderStyle.Section("On startup");
            var open = plugin.Config.OpenOnLoad;
            if (TraderStyle.Toggle("Open the plugin window", ref open)) { plugin.Config.OpenOnLoad = open; plugin.Save(); }
            ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
            TimelinePanel.DrawNotificationOptions(plugin);
            ImGui.Spacing(); ImGui.Separator();
            TraderStyle.Section("Shared configuration", "Reload settings after editing them outside this client.");
            if (TraderStyle.SecondaryButton("Reload shared settings")) plugin.ReloadSettings();
            TraderStyle.Help("StopCommand", "Stopping an operation", "Use Stop all or /ashetrader stop to stop operations on this client. Progress remains available in the task's Activity view.");
        }
        else
        {
            TraderStyle.Section("Recent local messages", "For detailed diagnostics, open the affected task's Activity view.");
            if (TraderStyle.SecondaryButton("Copy messages")) ImGui.SetClipboardText(string.Join("\n", plugin.Activity));
            if (plugin.Activity.Count == 0) TraderStyle.EmptyState("No messages yet", "Actions and outcomes on this client appear here.");
            foreach (var entry in plugin.Activity.Reverse().Take(100)) UiTone.Status(entry);
        }
    }

    private void DrawTradeLists()
    {
        if (TraderStyle.Tabs("ManualTradeViews", ManualViews, ref manualView)) { plugin.Config.Ui.ManualView = manualView; plugin.Save(); }
        var target = Plugin.TargetManager.Target as IPlayerCharacter;
        ImGui.TextWrapped(target == null ? "Target one of your other characters in-game." : $"Selected partner: {target.Name}@{target.HomeWorld.Value.Name}");
        TraderStyle.HelpText("Manual trade", "Both characters must target one another. Arm Receive items on the receiving client, then start Send items on the sender. Only your four main inventory bags are used.");
        if (manualView == 1)
        {
            TraderStyle.Section("Receive from your target", "Accepts incoming items from this character and offers nothing.");
            ImGui.BeginDisabled(plugin.Trader.IsRunning || plugin.Fuel.Active || plugin.Listings.Busy || target == null);
            if (TraderStyle.ActionButton("Arm receive from selected partner") && target != null)
            {
                var partner = target;
                plugin.QueueAction(() => { EnsureArIdle(); plugin.Trader.ArmReceiver(partner); });
            }
            ImGui.EndDisabled();
            if (target == null) UiTone.Wrapped(TraderStyle.Muted, "Select the sending character in-game to enable receive mode.");
            return;
        }
        ImGui.Separator();
        if (plugin.Trader.CompletedBatches > 0)
        {
            ImGui.TextUnformatted($"Last/current run: {plugin.Trader.CompletedBatches} verified batches.");
            foreach (var line in plugin.Trader.Remaining) ImGui.TextUnformatted($"Remaining: {ItemName(line.ItemId)}{(line.HighQuality ? " HQ" : "")} × {line.Quantity:N0}");
            ImGui.TextWrapped("Starting again uses the full saved list. After a partial run, reconcile your inventory and update the list first.");
        }
        ImGui.BeginDisabled(plugin.Trader.IsRunning || plugin.Fuel.Active);
        var list = plugin.Config.TradeLists.FirstOrDefault(x => x.Id == selectedList);
        TraderStyle.FieldLabel("Saved list");
        if (ImGui.BeginCombo("##SavedList", list?.Name ?? "Select a list"))
        {
            foreach (var candidate in plugin.Config.TradeLists)
                if (ImGui.Selectable($"{candidate.Name}##{candidate.Id}", candidate.Id == selectedList)) { selectedList = candidate.Id; list = candidate; }
            ImGui.EndCombo();
        }
        if (TraderStyle.ActionButton("New list"))
        {
            list = new TradeList { Name = $"Trade list {plugin.Config.TradeLists.Count + 1}" };
            plugin.Config.TradeLists.Add(list); selectedList = list.Id; plugin.Save();
        }
        if (list != null)
        {
            var name = list.Name;
            TraderStyle.FieldLabel("List name");
            if (ImGui.InputText("##ListName", ref name, 100)) { list.Name = name; plugin.Save(); }
            if (list.Items.Count > 0 && ImGui.BeginTable("ManualItems", 3, TraderStyle.DataTable | ImGuiTableFlags.ScrollY,
                new(0, Math.Min(TraderStyle.Px(280), (Math.Min(list.Items.Count, 6) + 1) * ImGui.GetFrameHeightWithSpacing()))))
            {
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Quantity", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(100));
                ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(96));
                ImGui.TableSetupScrollFreeze(0, 1); ImGui.TableHeadersRow();
                for (var index = 0; index < list.Items.Count; index++)
                {
                    var line = list.Items[index]; ImGui.PushID(index);
                    ImGui.TableNextRow(); ImGui.TableNextColumn();
                    ImGui.TextWrapped($"{ItemName(line.ItemId)}{(line.HighQuality ? " · HQ" : "")}");
                    ImGui.TableNextColumn(); ImGui.TextUnformatted($"{line.Quantity:N0}");
                    ImGui.TableNextColumn();
                    if (TraderStyle.SmallAction("Remove")) { list.Items.RemoveAt(index--); plugin.Save(); }
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            ImGui.Spacing();
            TraderStyle.SearchField("##FindManualItem", "Find an item to add…", ref search, 100);
            if (search.Length >= 2)
            {
                catalog ??= Plugin.DataManager.GetExcelSheet<Item>()
                    .Where(x => x.RowId > 19 && !x.IsUntradable && !x.Name.IsEmpty)
                    .Select(x => (x.RowId, x.Name.ToString())).ToList();
                TraderStyle.FieldLabel("Matching item");
                if (ImGui.BeginCombo("##ManualItem", selectedItem == 0 ? "Select matching item" : ItemName(selectedItem)))
                {
                    foreach (var item in catalog.Where(x => x.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).Take(100))
                        if (ImGui.Selectable($"{item.Name}##{item.Id}", selectedItem == item.Id)) selectedItem = item.Id;
                    ImGui.EndCombo();
                }
            }
            TraderStyle.Toggle("High quality", ref highQuality);
            TraderStyle.FieldLabel("Total quantity");
            ImGui.InputInt("##ManualQuantity", ref quantity, 1, 99);
            ImGui.BeginDisabled(selectedItem == 0 || quantity < 1);
            if (TraderStyle.ActionButton("Add item"))
            {
                if (list.Items.Any(x => x.ItemId == selectedItem && x.HighQuality == highQuality)) error = "That item and quality are already in this list. Remove its old entry before replacing it.";
                else { list.Items.Add(new TradeLine { ItemId = selectedItem, HighQuality = highQuality, Quantity = (uint)quantity }); plugin.Save(); error = string.Empty; }
            }
            ImGui.EndDisabled();
            ImGui.Spacing();
            ImGui.BeginDisabled(target == null || list.Items.Count == 0);
            if (TraderStyle.PrimaryButton("Start sending this list", new Vector2(220, 32)) && target != null)
            {
                var lines = list.Items.Select(x => new TradeLine { ItemId = x.ItemId, HighQuality = x.HighQuality, Quantity = x.Quantity }).ToArray();
                var partner = target;
                plugin.QueueAction(() => { EnsureArIdle(); plugin.Trader.StartSending(lines, partner); });
            }
            ImGui.EndDisabled();
            TraderStyle.HelpText("How manual trades work", "Transfers use your four main inventory bags. List quantities are per run; the saved list stays unchanged. Stop or logout ends the run.");
        }
        ImGui.EndDisabled();
    }

    private void EnsureArIdle()
    {
        var state = plugin.AutoRetainer.GetStatus();
        if (state.Ready && (state.Busy != false || state.MultiModeEnabled != false))
            throw new InvalidOperationException("Pause AutoRetainer's multi-mode and wait for its tasks to finish before starting a transfer.");
    }

    private void DrawCharacters()
    {
        ImGui.Spacing();
        if (TraderStyle.ActionButton("Import / refresh AutoRetainer roster")) plugin.QueueAction(ImportCharacters);
        TraderStyle.NextAction("Add current character");
        if (TraderStyle.ActionButton("Add current character")) plugin.QueueAction(AddCurrentCharacter);
        UiTone.Status(importStatus);
        TraderStyle.HelpText("Account labels", "Labels belong to Ashe's Trader. AutoRetainer's service-account number is metadata, not a unique login.");
        TraderStyle.SearchField("##CharacterFilter", "Find a character, world or account…", ref characterFilter);
        ImGui.SetNextItemWidth(TraderStyle.Px(200));
        ImGui.Combo("Sort by", ref characterSort, CharacterSorts, CharacterSorts.Length);
        if (cachedCharacterFilter != characterFilter || cachedCharacterSort != characterSort || Environment.TickCount64 >= charactersAfter)
        {
            if (cachedCharacterFilter != characterFilter || cachedCharacterSort != characterSort) characterPage = 0;
            cachedCharacterFilter = characterFilter; cachedCharacterSort = characterSort; charactersAfter = Environment.TickCount64 + 1000;
            var characters = plugin.Config.Characters.Where(c => c.Name.Contains(characterFilter, StringComparison.OrdinalIgnoreCase) || c.World.Contains(characterFilter, StringComparison.OrdinalIgnoreCase) || c.AccountLabel.Contains(characterFilter, StringComparison.OrdinalIgnoreCase));
            characterRows = (characterSort == 1 ? characters.OrderBy(c => c.Name) : characterSort == 2 ? characters.OrderBy(c => c.AccountLabel).ThenBy(c => c.Name) : characters.OrderBy(c => c.World).ThenBy(c => c.Name)).ToArray();
        }
        var rows = characterRows;
        TraderStyle.Pagination("CharacterPages", rows.Length, 50, ref characterPage);
        if (rows.Length == 0) { TraderStyle.EmptyState("No characters to show", "Import your roster or try another search."); return; }
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(760);
        if (!ImGui.BeginTable("Characters", wide ? 5 : 3, TraderStyle.DataTable | ImGuiTableFlags.ScrollY,
            new Vector2(0, Math.Max(TraderStyle.Px(180), ImGui.GetContentRegionAvail().Y)))) return;
        ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        if (wide) ImGui.TableSetupColumn("Home world");
        ImGui.TableSetupColumn("Account label", ImGuiTableColumnFlags.WidthStretch);
        if (wide) ImGui.TableSetupColumn("AR account", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(100));
        ImGui.TableSetupColumn("Switch", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(140));
        ImGui.TableSetupScrollFreeze(0, 1); ImGui.TableHeadersRow();
        foreach (var character in rows.Skip(characterPage * 50).Take(50))
        {
            ImGui.PushID(character.ContentId.ToString());
            ImGui.TableNextRow(); ImGui.TableNextColumn(); ImGui.TextWrapped(character.Name);
            if (wide) { ImGui.TableNextColumn(); ImGui.TextWrapped(character.World); }
            else UiTone.Wrapped(TraderStyle.Muted, $"{character.World} · AR {character.ServiceAccount + 1}");
            ImGui.TableNextColumn(); var label = character.AccountLabel;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputText("##account", ref label, 80)) { character.AccountLabel = label; plugin.Save(); }
            ImGui.TableNextColumn();
            if (wide) { ImGui.TextUnformatted((character.ServiceAccount + 1).ToString()); ImGui.TableNextColumn(); }
            ImGui.BeginDisabled(plugin.Trader.IsRunning || plugin.Fuel.Active);
            if (TraderStyle.SmallAction("Log in via AR"))
            {
                var identity = $"{character.Name}@{character.World}";
                plugin.QueueAction(() => { if (!plugin.AutoRetainer.TryRelog(identity, out var reason)) plugin.Record(reason); });
            }
            ImGui.EndDisabled(); ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private void AddCurrentCharacter()
    {
        var player = Plugin.ObjectTable.LocalPlayer;
        if (player == null || Plugin.PlayerState.ContentId == 0) { importStatus = "Log in before adding the current character."; return; }
        if (plugin.Config.Characters.All(x => x.ContentId != Plugin.PlayerState.ContentId))
            plugin.Config.Characters.Add(new CharacterProfile { ContentId = Plugin.PlayerState.ContentId, Name = player.Name.TextValue, World = player.HomeWorld.Value.Name.ToString() });
        plugin.Save();
        importStatus = "Current character is available in the roster and fuel settings.";
    }

    private void ImportCharacters()
    {
        plugin.Workflow.RefreshRosters();
        importStatus = plugin.Workflow.RosterStatus;
        plugin.Record(importStatus);
    }

    private static string ItemName(uint id) => Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(id, out var item) ? item.Name.ToString() : $"Item {id}";
}
