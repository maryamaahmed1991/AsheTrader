using System.Numerics;
using AsheTrader.Core;
using AsheTrader.Integrations;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace AsheTrader.Windows;

/// <summary>Local fuel queues are configured around worlds and shared FC credit pools.</summary>
internal sealed partial class FuelPanel(Plugin plugin)
{
    private string filter = "";
    private bool selectedOnly;
    private int page = plugin.Config.Ui.FuelPage;
    private static readonly string[] FuelTabs = ["Buyers", "Destinations", "Activity", "History"];
    private IReadOnlyList<FuelQueueEntry> previewRows = [];
    private long previewAfter;
    private IReadOnlyList<FuelQueueEntry> CachedPreview()
    {
        if (Environment.TickCount64 >= previewAfter) { previewRows = plugin.FuelQueue.Preview(); previewAfter = Environment.TickCount64 + 500; }
        return previewRows;
    }
    private string selectedCompany = "";
    private IGrouping<string, CharacterProfile>[] companyGroups = [];
    private string companyQuery = "";
    private bool companySelectedOnly;
    private long companyRefreshAfter;
    private int fuelQueuePage;
    private readonly Dictionary<ulong, FuelQueueEntry> characterPreviews = [];
    private long characterPreviewAfter;
    private FuelQueueEntry PreviewCharacter(CharacterProfile character)
    {
        if (Environment.TickCount64 >= characterPreviewAfter) { characterPreviews.Clear(); characterPreviewAfter = Environment.TickCount64 + 500; }
        if (!characterPreviews.TryGetValue(character.ContentId, out var entry)) characterPreviews[character.ContentId] = entry = plugin.FuelQueue.PreviewCharacter(character);
        return entry;
    }
    private bool wasRunning;
    private bool requestedRefresh;
    private long refreshAfter;
    private ulong selectedCharacter;
    private string houseName = "";
    private string houseFilter = "";
    private int housePage;
    private string houseWorldSearch = "";
    private int houseWorld;
    private int houseCity = 8;
    private int houseWard = 1;
    private int housePlot = 1;
    private bool addingHouse;
    private bool showLastRun;
    private string fuelHistorySearch = "";
    private Guid selectedReceipt;
    private string? diagnosticsToCopy;
    private int diagnosticCopyPending;
    private bool diagnosticsCopied;
    private List<(uint Id, string Name)>? worlds;

    private bool TransferLocked => plugin.Workflow.Busy || plugin.Workflow.Run is { Step: not Workflow.CoordinatorStep.Finished };
    private bool SettingsLocked => TransferLocked || (plugin.FuelQueue.HasUnfinishedRun || plugin.Utilities.HasUnfinishedRun) || plugin.Trader.IsRunning || plugin.Fuel.Active;

    internal float HeaderNavigationWidth => TraderStyle.TabsWidth(FuelTabs);

    internal void DrawHeaderNavigation()
    {
        UpdateActiveView();
        if (TraderStyle.Tabs("FuelViews", FuelTabs, ref page, bottomSpacing: false)) { plugin.Config.Ui.FuelPage = page; plugin.Save(); }
    }

    private void UpdateActiveView()
    {
        if (plugin.FuelQueue.Active && !wasRunning) page = 2;
        wasRunning = plugin.FuelQueue.Active;
    }

    internal void Draw()
    {
        if (Interlocked.Exchange(ref diagnosticsToCopy, null) is { } report)
        { ImGui.SetClipboardText(report); diagnosticsCopied = true; }
        if (!SettingsLocked && (!requestedRefresh || Environment.TickCount64 >= refreshAfter)) Refresh();
        UpdateActiveView();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(TraderStyle.Px(8), TraderStyle.Px(8)));
        ImGui.PushID(page);
        if (ImGui.BeginChild("FuelViewContent", new Vector2(0, 0)))
        {
            if (page is 0 or 2) DrawRunControls();
            if (page == 3) DrawHistory();
            else if (page == 2) DrawQueueProgress();
            else
            {
                if (SettingsLocked)
                    UiTone.Wrapped(UiTone.Warning, "Viewing setup only. Finish the saved queue to edit buyers or destinations.");
                if (page == 1)
                { ImGui.BeginDisabled(SettingsLocked); DrawHouses(); ImGui.EndDisabled(); }
                else DrawCharacters();
            }
            if (page is 0 or 1 && ImGui.CollapsingHeader("Setup details & refresh"))
            {
                UiTone.Wrapped(TraderStyle.Muted, plugin.FuelQueue.SetupStatus);
                ImGui.BeginDisabled(SettingsLocked);
                if (TraderStyle.SecondaryButton("Refresh setup")) Refresh();
                ImGui.EndDisabled();
                TraderStyle.HelpText("What refreshes?", "Imports this PC's AutoRetainer roster and Lifestream houses. Access is learned on normal logins; refreshing never switches characters.");
            }
        }
        ImGui.EndChild(); ImGui.PopID();
        ImGui.PopStyleVar();
    }

    private void Refresh()
    {
        requestedRefresh = true;
        refreshAfter = Environment.TickCount64 + 30_000;
        plugin.QueueAction(plugin.FuelQueue.RefreshSetup);
    }

    private void DrawRunControls()
    {
        var queue = plugin.FuelQueue;
        var run = queue.Run;
        var preview = CachedPreview();
        var selected = preview.Count;
        var configured = preview.Count(entry => entry.Status != FuelQueueEntryStatus.Skipped);
        if (TraderStyle.BeginSurface("FuelRunControls"))
        {
            if (run != null && queue.HasUnfinishedRun)
            {
                var complete = run.Entries.Count(e => e.Status is FuelQueueEntryStatus.Completed or FuelQueueEntryStatus.Skipped or FuelQueueEntryStatus.StorageFull);
                TraderStyle.Metrics("FuelTotals", UiIcon.Person,$"{complete} / {run.Entries.Count}","Buyers processed",UiIcon.Fuel,$"{run.TotalPurchased:N0}","Tanks purchased",UiIcon.Items,$"{run.TotalDeposited:N0}","Tanks stored");
                TraderStyle.Badge(queue.Active ? "Running" : "Paused", queue.Active ? TraderStyle.Success : TraderStyle.Gold);
                UiTone.Progress(run.Entries.Count == 0 ? 0 : (float)complete / run.Entries.Count, new(-1, TraderStyle.Px(4)), run.Paused);
            }
            if (queue.HasUnfinishedRun || run is { Finished: true }) UiTone.Status(queue.Status);
            else TraderStyle.Metrics("FuelSetupTotals",UiIcon.Person,$"{selected}","Selected buyers",UiIcon.Check,$"{configured}","Ready to run",UiIcon.Warning,$"{selected-configured}","Need setup");

            if (queue.HasUnfinishedRun)
            {
                ImGui.BeginDisabled(TransferLocked || plugin.Trader.IsRunning);
                if (TraderStyle.PrimaryButton(queue.Active ? "Pause run" : "Resume run"))
                    plugin.QueueAction(() => { if (queue.Active) queue.Pause(); else queue.Resume(); });
                ImGui.EndDisabled(); TraderStyle.NextAction("End queue…");
                if (TraderStyle.ConfirmButton("EndFuelQueue", "End queue…", "End this fuel queue?", "Completed purchases and deposits stay recorded. Remaining buyers will not run.", "End queue")) plugin.QueueAction(queue.End);
            }
            else
            {
                ImGui.BeginDisabled(TransferLocked || plugin.Trader.IsRunning || plugin.Fuel.Active || configured == 0);
                if (TraderStyle.PrimaryButton("Start fuel run")) plugin.QueueAction(queue.Start);
                ImGui.EndDisabled();
            }
            TraderStyle.NextAction("Run options");
            if (TraderStyle.SecondaryButton("Run options")) ImGui.OpenPopup("FuelRunOptions");
            TraderStyle.DialogSize(440, 180);
            if (ImGui.BeginPopup("FuelRunOptions"))
            {
                var enableAr = queue.HasUnfinishedRun ? queue.Run!.EnableAutoRetainerAfterCompletion : plugin.Config.FuelSettings.EnableAutoRetainerAfterCompletion;
                if (CompletionOption.Draw(ref enableAr, queue.HasUnfinishedRun, false)) { plugin.Config.FuelSettings.EnableAutoRetainerAfterCompletion = enableAr; plugin.Save(); }
                CompletionOption.Status(plugin);
                ImGui.EndPopup();
            }
            if (page == 2)
            {
                TraderStyle.NextAction("Copy diagnostics");
            ImGui.BeginDisabled(Volatile.Read(ref diagnosticCopyPending) != 0);
            if (TraderStyle.SecondaryButton(diagnosticsCopied ? "Diagnostics copied" : "Copy diagnostics"))
            {
                diagnosticsCopied = false; Interlocked.Exchange(ref diagnosticCopyPending, 1);
                plugin.QueueAction(() =>
                {
                    try { Volatile.Write(ref diagnosticsToCopy, plugin.Workflow.CaptureDiagnosticReport()); }
                    catch (Exception ex) { Volatile.Write(ref diagnosticsToCopy, $"Ashe's Trader diagnostic capture failed: {ex.Message}"); }
                    finally { Interlocked.Exchange(ref diagnosticCopyPending, 0); }
                });
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Copy this PC's queue state for troubleshooting. Includes character and retainer identifiers; excludes pairing keys and chat.");
            }
            if (!queue.HasUnfinishedRun) DrawFuelEstimate(preview);
            if (TransferLocked) UiTone.Wrapped(UiTone.Warning, "Finish the transfer job before starting fuel purchases.");
            if (!string.IsNullOrEmpty(queue.HistoryStatus)) UiTone.Wrapped(UiTone.Warning, queue.HistoryStatus);
        }
        TraderStyle.EndSurface();
    }

    private void DrawCharacters()
    {
        ImGui.SetNextItemWidth(-1);
        TraderStyle.SearchField("##FuelRosterSearch", "Find a world, company or buyer…", ref filter, 200);
        TraderStyle.Toggle("Selected companies only", ref selectedOnly);
        if (companyQuery != filter || companySelectedOnly != selectedOnly || Environment.TickCount64 >= companyRefreshAfter)
        {
            companyQuery = filter; companySelectedOnly = selectedOnly; companyRefreshAfter = Environment.TickCount64 + 1000;
            companyGroups = plugin.Config.Characters.GroupBy(FuelQueuePlanner.CompanyKey)
                .Where(g => (!selectedOnly || g.Any(c => c.Fuel.Enabled)) && (string.IsNullOrWhiteSpace(filter)
                    || g.Any(c => c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || c.World.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || CompanyName(c).Contains(filter, StringComparison.OrdinalIgnoreCase))))
                .OrderBy(g => g.First().World, StringComparer.OrdinalIgnoreCase).ThenBy(g => CompanyName(g.First()), StringComparer.OrdinalIgnoreCase).ToArray();
        }
        var groups = companyGroups;
        if (groups.Length == 0)
        {
            TraderStyle.Section("No buyers to show", plugin.Config.Characters.Count == 0
                ? "Refresh setup below to import this PC's AutoRetainer characters." : "Try a different search or turn off the selected-company filter.");
            return;
        }
        if (!groups.Any(g => g.Key == selectedCompany)) selectedCompany = groups[0].Key;
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(800);
        if (wide && ImGui.BeginTable("FuelCompanyWorkspace", 2, ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Companies", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(245));
            ImGui.TableSetupColumn("Buyer setup", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableNextColumn(); DrawCompanyPicker(groups);
            ImGui.TableNextColumn(); DrawSelectedCompany(groups);
            ImGui.EndTable();
        }
        else
        {
            ImGui.SetNextItemWidth(-1);
            var current = groups.First(g => g.Key == selectedCompany).First();
            if (ImGui.BeginCombo("##ActiveFuelCompany", $"{current.World} · {CompanyName(current)}"))
            {
                foreach (var world in groups.GroupBy(g => g.First().World))
                {
                    ImGui.TextColored(TraderStyle.Muted, world.Key);
                    foreach (var group in world)
                        if (ImGui.Selectable($"{CompanyName(group.First())} · {group.Count(c => c.Fuel.Enabled)}/{group.Count()} selected##{group.Key}", selectedCompany == group.Key))
                            selectedCompany = group.Key;
                }
                ImGui.EndCombo();
            }
            DrawSelectedCompany(groups);
        }
    }

    private void DrawCompanyPicker(IEnumerable<IGrouping<string, CharacterProfile>> groups)
    {
        foreach (var world in groups.GroupBy(g => g.First().World))
        {
            ImGui.TextColored(TraderStyle.Text, world.Key.ToUpperInvariant());
            foreach (var group in world)
            {
                var title = CompanyName(group.First());
                // Keep the navigation label inside its narrow column; full names remain in the detail pane.
                while (title.Length > 3 && ImGui.CalcTextSize(title).X > ImGui.GetContentRegionAvail().X - TraderStyle.Px(30)) title = title[..^2];
                if (title != CompanyName(group.First())) title += "…";
                if (TraderStyle.NavButton($"FC{group.Key}", title, $"{group.Count(c => c.Fuel.Enabled)} / {group.Count()} buyers selected", selectedCompany == group.Key))
                    selectedCompany = group.Key;
            }
            ImGui.Spacing();
        }
    }

    private void DrawSelectedCompany(IEnumerable<IGrouping<string, CharacterProfile>> groups)
    {
        var group = groups.First(g => g.Key == selectedCompany);
        DrawCompany(group.Key, group.OrderBy(c => c.Fuel.QueueOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private void DrawCompany(string companyKey, IReadOnlyList<CharacterProfile> characters)
    {
        var first = characters[0];
        var rule = plugin.Config.FuelSettings.Companies.GetValueOrDefault(companyKey) ?? new FuelCompanyRule();
        ImGui.PushID(companyKey);
        if (TraderStyle.BeginSurface("FuelCompany"))
        {
            TraderStyle.Section(CompanyName(first), $"{first.World} · {characters.Count(c => c.Fuel.Enabled)} of {characters.Count} buyers selected");
            var snapshot = characters.Where(c => c.FreeCompanyCredits.HasValue).OrderByDescending(c => c.FreeCompanyCreditsObservedAt).FirstOrDefault();
            if (snapshot != null)
            {
                TraderStyle.Badge($"{snapshot.FreeCompanyCredits:N0} credits · cached", TraderStyle.Muted);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Cached balance · {snapshot.FreeCompanyCreditsObservedAt?.ToLocalTime():g}. Live credits and spending permission are checked at the supplier.");
            }
            if (first.FreeCompanyId == 0) UiTone.Wrapped(UiTone.Warning, "No FC membership. These buyers will be skipped.");
            else if (!first.FreeCompanyId.HasValue) UiTone.Wrapped(UiTone.Warning, "FC membership will be checked on login.");
            ImGui.Spacing(); TraderStyle.Section("Destination & budget");
            ImGui.BeginDisabled(SettingsLocked);
            DrawCompanyDestination(companyKey, first.World, rule);
            var reserve = rule.CreditReserve;
            TraderStyle.FieldLabel("FC credits to keep");
            if (EditUInt("##CreditReserve", ref reserve)) { rule.CreditReserve = reserve; SaveRule(companyKey, rule); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Shared by every buyer in this FC. Set zero to spend all affordable credits.");
            ImGui.EndDisabled();
            ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
            TraderStyle.Guide("Buyers & priority", "Buyers run from top to bottom. Select a name to edit its purchase and storage settings.");
            ImGui.BeginDisabled(SettingsLocked);
            if (TraderStyle.SmallAction("Select all in FC")) { foreach (var c in characters) Enable(c, true); plugin.Save(); }
            TraderStyle.NextAction("Clear FC selection");
            if (TraderStyle.SmallAction("Clear FC selection")) { foreach (var c in characters) c.Fuel.Enabled = false; plugin.Save(); }
            ImGui.EndDisabled();
            foreach (var character in characters) DrawCharacter(character, characters, rule);
            if (ImGui.TreeNode("Company display name"))
            {
                var label = rule.NameOverride; ImGui.SetNextItemWidth(-1);
                ImGui.BeginDisabled(SettingsLocked);
                if (ImGui.InputTextWithHint("##CompanyLabel", "Optional display name", ref label, 128)) { rule.NameOverride = label; SaveRule(companyKey, rule); }
                ImGui.EndDisabled();
                ImGui.TreePop();
            }
        }
        TraderStyle.EndSurface(); ImGui.PopID();
    }

    private void DrawCharacter(CharacterProfile character, IReadOnlyList<CharacterProfile> siblings, FuelCompanyRule rule)
    {
        ImGui.PushID(character.ContentId.ToString());
        if (ImGui.BeginTable("FuelCharacterRow", 3, ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Select", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(26));
            ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Order", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(145));
            ImGui.TableNextRow(); ImGui.TableNextColumn();
            var enabled = character.Fuel.Enabled;
            ImGui.BeginDisabled(SettingsLocked);
            if (ImGui.Checkbox("##Enabled", ref enabled)) { Enable(character, enabled); plugin.Save(); }
            ImGui.EndDisabled();
            ImGui.TableNextColumn();
            if (ImGui.Selectable($"{character.Name}##Details", selectedCharacter == character.ContentId))
                selectedCharacter = selectedCharacter == character.ContentId ? 0 : character.ContentId;
            var preview = PreviewCharacter(character);
            var assignedId = character.Fuel.HouseId ?? rule.HouseId;
            var assigned = plugin.Config.Houses.FirstOrDefault(house => house.Id == assignedId);
            var caretaker = !character.Fuel.HouseId.HasValue && rule.UseCaretaker;
            var valid = caretaker || assigned != null && IsSameWorld(assigned, character.World);
            UiTone.Wrapped(valid || preview.AutomaticDestination ? TraderStyle.Muted : UiTone.Warning,
                preview.AutomaticDestination ? $"Automatic · {DestinationLabel(preview)}"
                    : caretaker ? $"Resident Caretaker · {LifestreamClient.DistrictName(rule.CaretakerCity)}"
                    : assigned == null ? "Choose a fuel destination" : valid ? assigned.Name : "Assigned house is on another world");
            DrawAccess(character, detailed: false, preview);
            ImGui.TableNextColumn();
            var index = -1;
            for (var i = 0; i < siblings.Count; i++) if (siblings[i].ContentId == character.ContentId) { index = i; break; }
            ImGui.BeginDisabled(SettingsLocked || index <= 0);
            if (TraderStyle.SmallAction("Up")) MoveCharacter(siblings, index, -1);
            ImGui.EndDisabled();
            TraderStyle.NextAction("Down");
            ImGui.BeginDisabled(SettingsLocked || index < 0 || index + 1 >= siblings.Count);
            if (TraderStyle.SmallAction("Down")) MoveCharacter(siblings, index, 1);
            ImGui.EndDisabled();
            ImGui.EndTable();
        }
        if (selectedCharacter == character.ContentId)
        { ImGui.BeginDisabled(SettingsLocked); DrawCharacterOptions(character, rule); ImGui.EndDisabled(); }
        ImGui.Separator();
        ImGui.PopID();
    }

    private void DrawCharacterOptions(CharacterProfile character, FuelCompanyRule rule)
    {
        var fuel = character.Fuel;
        ImGui.Indent(TraderStyle.Px(12));
        TraderStyle.Section("Buyer preferences", character.Name);
        var overrideHouse = fuel.HouseId.HasValue;
        if (TraderStyle.Toggle("Use a different house", ref overrideHouse))
        {
            fuel.HouseId = overrideHouse ? HousesForWorld(character.World).FirstOrDefault()?.Id : null;
            plugin.Save();
        }
        if (overrideHouse)
        {
            var house = fuel.HouseId;
            if (HouseSelector("##CharacterHouse", character.World, ref house, "Choose a workshop")) { fuel.HouseId = house; plugin.Save(); }
        }
        else
        {
            var house = plugin.Config.Houses.FirstOrDefault(candidate => candidate.Id == rule.HouseId);
            UiTone.Wrapped(TraderStyle.Muted, rule.AutomaticDestination ? "Uses automatic destination selection for this buyer."
                : rule.UseCaretaker
                ? $"Uses FC destination: Resident Caretaker · {LifestreamClient.DistrictName(rule.CaretakerCity)}"
                : $"Uses FC destination: {house?.Name ?? "not selected"}");
        }
        if (ImGui.TreeNode("Route details & access requirements"))
        { DrawAccess(character, detailed: true); ImGui.TreePop(); }
        ImGui.Spacing();
        ImGui.TextUnformatted("Purchase plan");
        var exhaust = fuel.ExhaustCredits;
        var changed = false;
        if (TraderStyle.Choice("FuelBudget","Use FC budget",UiIcon.Fuel,exhaust)) { exhaust = true; changed = true; }
        TraderStyle.NextAction("Restock to amount");
        if (TraderStyle.Choice("FuelTarget","Restock to amount",UiIcon.Items,!exhaust)) { exhaust = false; changed = true; }
        if (changed)
        {
            fuel.ExhaustCredits = exhaust;
            if (!exhaust && fuel.TargetQuantity == 0) { fuel.BuyBelow = 1; fuel.TargetQuantity = 999; }
            plugin.Save();
        }
        if (exhaust) TraderStyle.HelpText("FC budget", "Keep buying until the FC credit reserve is reached or storage is full.");
        if (!exhaust)
        {
            var below = fuel.BuyBelow;
            TraderStyle.FieldLabel("Buy when carrying fewer than");
            if (EditUInt("##BuyBelow", ref below)) { fuel.BuyBelow = below; plugin.Save(); }
            var target = fuel.TargetQuantity;
            TraderStyle.FieldLabel("Restock to");
            if (EditUInt("##TargetQuantity", ref target)) { fuel.TargetQuantity = target; plugin.Save(); }
        }
        ImGui.Spacing();
        ImGui.TextUnformatted("Storage");
        var deposit = fuel.DepositToRetainers;
        if (TraderStyle.Toggle("Store in retainers", ref deposit)) { fuel.DepositToRetainers = deposit; plugin.Save(); }
        if (deposit)
        {
            var keep = fuel.KeepCarried;
            TraderStyle.FieldLabel("Tanks to keep carried");
            if (EditUInt("##KeepCarried", ref keep)) { fuel.KeepCarried = keep; plugin.Save(); }
            TraderStyle.HelpText("Storage behavior", "Stores all carried tanks above this amount, including fuel already in your bags, then continues buying. Uses this character's home-world bell and configured retainer selection.");
        }
        ImGui.Unindent(TraderStyle.Px(12));
    }

    private void DrawAccess(CharacterProfile character, bool detailed, FuelQueueEntry? entry = null)
    {
        entry ??= plugin.FuelQueue.PreviewCharacter(character);
        if (entry.Status == FuelQueueEntryStatus.Skipped)
        {
            UiTone.Wrapped(UiTone.Error, "Needs attention · " + entry.Note);
            return;
        }
        if (entry.AutomaticDestination && string.IsNullOrEmpty(entry.DestinationReason))
        {
            UiTone.Wrapped(TraderStyle.Muted, "Automatic · destination checked on login");
            if (detailed) UiTone.Wrapped(TraderStyle.Muted, "No verified route in the cached access data. The queue will check this buyer's own current access before travelling; it will skip with a reason if none is available.");
            return;
        }
        var access = plugin.FuelAccess.Assess(character, entry);
        var manualEntry = access.Status == FuelAccessStatus.Unknown && access.Kind == FuelAccessRouteKind.Unavailable;
        var tone = manualEntry ? UiTone.Warning : access.Status switch
        {
            FuelAccessStatus.Eligible => UiTone.Good,
            FuelAccessStatus.Ineligible => UiTone.Warning,
            _ => TraderStyle.Muted,
        };
        var label = manualEntry ? "Manual entry needed" : access.Status switch
        {
            FuelAccessStatus.Eligible => "Route available",
            FuelAccessStatus.Ineligible => "Route unavailable",
            _ => "Check on login",
        };
        UiTone.Wrapped(tone, $"{label} · {access.RouteLabel}");
        if (!detailed)
        {
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(access.Reason);
            return;
        }
        UiTone.Wrapped(tone, access.Reason);
        if (entry.AutomaticDestination) UiTone.Wrapped(UiTone.Info, "Selection: " + entry.DestinationReason);
        if (!string.IsNullOrWhiteSpace(access.RecommendedRoute))
            UiTone.Wrapped(UiTone.Info, "Recommended: " + access.RecommendedRoute);
        if (access.SnapshotObservedAtUtc is { } observed)
            UiTone.Wrapped(TraderStyle.Muted, $"Access observed {observed.ToLocalTime():g}. Rechecked before travel when this character is logged in.");
        UiTone.Wrapped(TraderStyle.Muted, "Travel access does not guarantee workshop entry or permission to spend FC credits. Those are verified at the destination.");
        ImGui.Spacing();
    }

    private void DrawHistory()
    {
        var receipts = plugin.FuelQueue.History;
        TraderStyle.Section("Fuel run history", "Finished and ended runs on this client");
        TraderStyle.SearchField("##FuelHistorySearch", "Find a buyer, company or world…", ref fuelHistorySearch);
        receipts = receipts.Where(r => r.Buyers.Any(b => (b.CharacterName + " " + b.World + " " + b.CompanyName).Contains(fuelHistorySearch, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (receipts.Count == 0)
        { UiTone.Wrapped(TraderStyle.Muted, fuelHistorySearch.Length > 0 ? "No matching runs. Try another buyer, company or world." : "Your first receipt appears when a fuel queue finishes or is ended after reconciliation."); return; }
        if (!receipts.Any(r => r.Id == selectedReceipt)) selectedReceipt = receipts[0].Id;
        var receipt = receipts.First(r => r.Id == selectedReceipt);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##FuelReceipt", $"{receipt.FinishedAtUtc.ToLocalTime():g} · {receipt.Purchased:N0} tanks · {(receipt.EndedByUser ? "Ended" : "Finished")}"))
        {
            foreach (var row in receipts)
                if (ImGui.Selectable($"{row.FinishedAtUtc.ToLocalTime():g} · {row.Purchased:N0} tanks · {row.Buyers.Count} buyers##{row.Id}", row.Id == selectedReceipt)) selectedReceipt = row.Id;
            ImGui.EndCombo();
        }
        receipt = receipts.First(r => r.Id == selectedReceipt);
        if (TraderStyle.BeginCard("FuelReceipt"))
        {
            TraderStyle.Badge(receipt.EndedByUser ? "ENDED BY USER" : "FINISHED", receipt.EndedByUser ? TraderStyle.Gold : TraderStyle.Accent);
            TraderStyle.Metrics("FuelReceiptTotals", UiIcon.Fuel, $"{receipt.Purchased:N0}", "Tanks purchased", UiIcon.Items, $"{receipt.Deposited:N0}", "Tanks stored", UiIcon.Person, $"{receipt.Buyers.Count}", "Buyers");
            UiTone.Wrapped(TraderStyle.Muted, receipt.CreditsSpent is { } credits ? $"{credits:N0} FC credits spent on confirmed purchases" : "Credit spending was not recorded for this older run.");
            if (receipt.StartedAtUtc is { } started)
                UiTone.Wrapped(TraderStyle.Muted, $"Elapsed: {Math.Floor((receipt.FinishedAtUtc - started).TotalHours):00}:{(receipt.FinishedAtUtc - started).Minutes:00}:{(receipt.FinishedAtUtc - started).Seconds:00} (includes pauses). Started {started.ToLocalTime():g}");
            if (receipt.FinishTimeEstimated)
                UiTone.Wrapped(TraderStyle.Muted, "Imported older saved run: the date shown is its import date; original finish time was not recorded.");
            if (TraderStyle.SecondaryButton("Copy receipt")) ImGui.SetClipboardText(FuelRunHistory.Format(receipt));
            TraderStyle.NextAction("Retry skipped buyers");
            ImGui.BeginDisabled(SettingsLocked || !receipt.Buyers.Any(b => b.Status == FuelQueueEntryStatus.Skipped));
            if (TraderStyle.SecondaryButton("Retry skipped buyers"))
            { var id = receipt.Id; plugin.QueueAction(() => plugin.FuelQueue.RetrySkipped(id)); page = 2; }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Starts a new queue for these skipped buyers using current destinations and budgets. Completed buyers are excluded. Your saved selection stays unchanged.");
            foreach (var buyer in receipt.Buyers)
            {
                ImGui.Separator();
                UiTone.Wrapped(TraderStyle.Text, $"{buyer.CharacterName}@{buyer.World} · {buyer.CompanyName}");
                var status = receipt.EndedByUser && buyer.Status is FuelQueueEntryStatus.Queued or FuelQueueEntryStatus.Running ? "Stopped" : buyer.Status.ToString();
                UiTone.Wrapped(buyer.Status == FuelQueueEntryStatus.Completed ? UiTone.Good : TraderStyle.Gold,
                    $"{status} · {buyer.Purchased:N0} bought · {buyer.Deposited:N0} stored");
                if (!string.IsNullOrWhiteSpace(buyer.Destination)) UiTone.Wrapped(TraderStyle.Muted, buyer.Destination);
                if (!string.IsNullOrWhiteSpace(buyer.Note)) UiTone.Wrapped(TraderStyle.Muted, buyer.Note);
            }
        }
        TraderStyle.EndCard();
    }

    private static string DestinationLabel(FuelQueueEntry entry) => entry.AutomaticDestination && string.IsNullOrEmpty(entry.DestinationReason)
        ? "choose on login" : entry.UseCaretaker ? $"{LifestreamClient.DistrictName(entry.CaretakerCity)} caretaker" : entry.HouseName;

    private void DrawQueueProgress()
    {
        var run = plugin.FuelQueue.Run;
        if (run is { Finished: true }) ImGui.Checkbox("Show last run instead of preview", ref showLastRun);
        var showingRun = run is { Finished: false } || run != null && showLastRun;
        IReadOnlyList<FuelQueueEntry> entries = showingRun ? run!.Entries : CachedPreview();
        if (entries.Count == 0)
        {
            TraderStyle.Section("Your next fuel run", "Select buyers and destinations to build a queue. Each PC runs independently.");
            if (TraderStyle.PrimaryButton("Choose buyers")) page = 0;
            return;
        }
        if (TraderStyle.BeginCard("FuelQueuePreview"))
        {
            TraderStyle.Guide(run is { Finished: false } ? "Live itinerary" : showingRun ? "Last run results" : "Your next run",
                "Grouped by world and company. When storage fills, the next buyer in that FC takes over.");
            TraderStyle.Pagination("FuelQueuePages", entries.Count, 50, ref fuelQueuePage);
            var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(620);
            if (ImGui.BeginTable("FuelQueueRows", wide ? 3 : 2, TraderStyle.DataTable))
            {
                ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch);
                if (wide) ImGui.TableSetupColumn("Result", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(125));
                ImGui.TableSetupColumn(showingRun ? wide ? "Tanks" : "Result & tanks" : "Purchase plan", ImGuiTableColumnFlags.WidthStretch, .8f);
                ImGui.TableHeadersRow();
                foreach (var entry in entries.Skip(fuelQueuePage * 50).Take(50))
                {
                    ImGui.TableNextRow(); ImGui.TableNextColumn();
                    ImGui.TextWrapped(entry.CharacterName);
                    UiTone.Wrapped(TraderStyle.Muted, $"{entry.World} · {(entry.AutomaticDestination ? "Auto: " : "")}{DestinationLabel(entry)}");
                    if (!string.IsNullOrWhiteSpace(entry.Note)) UiTone.Wrapped(TraderStyle.Muted, entry.Note);
                    if (!showingRun && plugin.Config.Characters.FirstOrDefault(character => character.ContentId == entry.CharacterId) is { } buyer)
                        DrawAccess(buyer, detailed: false, entry);
                    ImGui.TableNextColumn();
                    var tone = entry.Status switch
                    {
                        FuelQueueEntryStatus.Running => UiTone.Info,
                        FuelQueueEntryStatus.Completed => UiTone.Good,
                        FuelQueueEntryStatus.Skipped or FuelQueueEntryStatus.StorageFull => UiTone.Warning,
                        _ => TraderStyle.Muted,
                    };
                    UiTone.Wrapped(tone, entry.Status == FuelQueueEntryStatus.StorageFull ? "Storage full" : entry.Status.ToString());
                    if (wide) ImGui.TableNextColumn();
                    if (showingRun)
                    { UiTone.Wrapped(TraderStyle.Accent, $"{entry.Purchased:N0} bought"); UiTone.Wrapped(TraderStyle.Muted, $"{entry.Deposited:N0} stored"); }
                    else
                    { ImGui.TextWrapped(entry.ExhaustCredits ? "Use FC budget" : $"To {entry.TargetQuantity:N0}"); UiTone.Wrapped(TraderStyle.Muted, entry.DepositToRetainers ? "Retainer storage" : "Carry only"); }
                }
                ImGui.EndTable();
            }
        }
        TraderStyle.EndCard();
    }

    private void DrawHouses()
    {
        if (TraderStyle.BeginCard("FuelHouseLibrary"))
        {
            TraderStyle.Guide("Destination library", "Saved workshops are available to every buyer on the same world. Lifestream houses are imported automatically. No workshop? Choose Resident Caretaker in the Buyers view instead.");
            if (TraderStyle.PrimaryButton("Add a house")) { addingHouse = true; ImGui.OpenPopup("Add destination"); }
            TraderStyle.NextAction("Record this workshop");
            if (TraderStyle.SecondaryButton("Record this workshop")) plugin.QueueAction(plugin.FuelQueue.CaptureHouse);
            TraderStyle.DialogSize(520, 570);
            if (ImGui.BeginPopupModal("Add destination", ImGuiWindowFlags.NoResize))
            {
                ImGui.BeginChild("HouseForm", new(0, 0));
                DrawHouseForm();
                if (!addingHouse) ImGui.CloseCurrentPopup();
                ImGui.EndChild(); ImGui.EndPopup();
            }
        }
        TraderStyle.EndCard();
        if (TraderStyle.SearchField("##HouseSearch", "Find a destination by house, world or address…", ref houseFilter)) housePage = 0;
        var houses = plugin.Config.Houses.Where(h => houseFilter.Length == 0 || h.Name.Contains(houseFilter, StringComparison.OrdinalIgnoreCase) || HouseWorldName(h).Contains(houseFilter, StringComparison.OrdinalIgnoreCase) || AddressLabel(h).Contains(houseFilter, StringComparison.OrdinalIgnoreCase)).OrderBy(HouseWorldName).ThenBy(h => h.Name).ToArray();
        TraderStyle.Pagination("HousePages", houses.Length, 25, ref housePage);
        foreach (var world in houses.Skip(housePage * 25).Take(25).GroupBy(HouseWorldName))
        {
            ImGui.PushID(world.Key);
            if (TraderStyle.BeginCard("FuelWorldHouses"))
            {
                TraderStyle.Section(world.Key, $"{world.Count()} registered house{(world.Count() == 1 ? "" : "s")}");
                foreach (var house in world)
                {
                    ImGui.PushID(house.Id.ToString());
                    ImGui.TextColored(TraderStyle.Text, house.Name);
                    UiTone.Wrapped(TraderStyle.Muted, AddressLabel(house));
                    if (ImGui.TreeNode("Rename house"))
                    {
                        var name = house.Name;
                        ImGui.SetNextItemWidth(-1);
                        if (ImGui.InputText("##HouseName", ref name, 128)) { house.Name = name; plugin.Save(); }
                        ImGui.TreePop();
                    }
                    ImGui.Separator();
                    ImGui.PopID();
                }
            }
            TraderStyle.EndCard();
            ImGui.PopID();
        }
        if (houses.Length == 0)
            TraderStyle.EmptyState("No matching destinations", "Add a house, import Lifestream addresses with Refresh setup, or change the search.");
    }

    private void DrawHouseForm()
    {
        ImGui.Separator();
        ImGui.TextDisabled("New workshop house");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##NewHouseName", "House label", ref houseName, 128);
        worlds ??= Plugin.DataManager.GetExcelSheet<World>().Where(world => world.IsPublic && !world.Name.IsEmpty)
            .Select(world => (world.RowId, world.Name.ToString())).OrderBy(world => world.Item2, StringComparer.OrdinalIgnoreCase).ToList();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##NewHouseWorld", worlds.FirstOrDefault(world => world.Id == houseWorld).Name ?? "Select world"))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##HouseWorldSearch", "Find world...", ref houseWorldSearch, 100);
            foreach (var world in worlds.Where(world => world.Name.Contains(houseWorldSearch, StringComparison.OrdinalIgnoreCase)))
                if (ImGui.Selectable(world.Name, world.Id == houseWorld)) { houseWorld = (int)world.Id; houseWorldSearch = ""; }
            ImGui.EndCombo();
        }
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##NewHouseDistrict", LifestreamClient.DistrictName(houseCity)))
        {
            foreach (var city in new[] { 8, 2, 9, 111, 70 })
                if (ImGui.Selectable(LifestreamClient.DistrictName(city), city == houseCity)) houseCity = city;
            ImGui.EndCombo();
        }
        ImGui.SetNextItemWidth(TraderStyle.Px(140));
        if (ImGui.InputInt("Ward", ref houseWard)) houseWard = Math.Clamp(houseWard, 1, 30);
        ImGui.SetNextItemWidth(TraderStyle.Px(140));
        if (ImGui.InputInt("Plot", ref housePlot)) housePlot = Math.Clamp(housePlot, 1, 60);
        ImGui.BeginDisabled(houseWorld == 0 || string.IsNullOrWhiteSpace(houseName));
        if (TraderStyle.PrimaryButton("Register house"))
        {
            var name = houseName.Trim(); var world = houseWorld; var city = houseCity; var ward = houseWard; var plot = housePlot;
            plugin.QueueAction(() => plugin.FuelQueue.RegisterHouse(name, (uint)world, city, ward, plot));
            addingHouse = false; houseName = "";
        }
        ImGui.EndDisabled();
        TraderStyle.NextAction("Cancel");
        if (TraderStyle.SecondaryButton("Cancel")) addingHouse = false;
    }

    private bool HouseSelector(string id, string world, ref Guid? value, string empty)
    {
        var chosenId = value;
        var selected = plugin.Config.Houses.FirstOrDefault(house => house.Id == chosenId);
        var changed = false;
        var current = selected != null && IsSameWorld(selected, world) ? selected.Name : selected != null ? "Choose a house on this world" : empty;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo(id, current))
        {
            if (ImGui.Selectable("Not assigned", value == null)) { value = null; changed = true; }
            var candidates = HousesForWorld(world);
            foreach (var house in candidates)
                if (ImGui.Selectable($"{house.Name} · {AddressLabel(house)}##{house.Id}", value == house.Id)) { value = house.Id; changed = true; }
            if (candidates.Count == 0) ImGui.TextDisabled("Register a workshop on this world first.");
            ImGui.EndCombo();
        }
        return changed;
    }

    private void DrawCompanyDestination(string companyKey, string world, FuelCompanyRule rule)
    {
        var chosen = plugin.Config.Houses.FirstOrDefault(house => house.Id == rule.HouseId);
        if (TraderStyle.Choice("AutoDestination","Automatic",UiIcon.Pin,rule.AutomaticDestination))
        { rule.AutomaticDestination = true; SaveRule(companyKey,rule); }
        TraderStyle.Tooltip("Choose a reachable supplier for each buyer; individual house overrides stay fixed.");
        TraderStyle.NextAction("Saved house");
        if (TraderStyle.Choice("HouseDestination","Saved house",UiIcon.Store,!rule.AutomaticDestination && !rule.UseCaretaker))
        { rule.AutomaticDestination=false; rule.UseCaretaker=false; SaveRule(companyKey,rule); }
        TraderStyle.NextAction("Caretaker");
        if (TraderStyle.Choice("CaretakerDestination","Caretaker",UiIcon.Person,!rule.AutomaticDestination && rule.UseCaretaker))
        { rule.AutomaticDestination=false; rule.UseCaretaker=true; rule.HouseId=null; SaveRule(companyKey,rule); }
        if (rule.AutomaticDestination)
        {
            TraderStyle.HelpText("How routes are chosen", "Prefers the current location, a previously successful supplier, then FC estate routes and verified city routes. Workshop entry is checked on arrival. Individual house overrides stay fixed.");
            return;
        }
        if (!rule.UseCaretaker)
        {
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##CompanyDestination",chosen != null && IsSameWorld(chosen,world) ? chosen.Name : "Choose a same-world house…"))
            {
                foreach (var house in HousesForWorld(world))
                    if (ImGui.Selectable($"{house.Name} · {AddressLabel(house)}##{house.Id}",rule.HouseId==house.Id))
                    { rule.HouseId=house.Id; SaveRule(companyKey,rule); }
                ImGui.EndCombo();
            }
            if (chosen==null || !IsSameWorld(chosen,world)) UiTone.Wrapped(UiTone.Warning,"Select a registered house on this buyer's world.");
            return;
        }
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##CaretakerDistrict", LifestreamClient.DistrictName(rule.CaretakerCity)))
        {
            foreach (var city in new[] { 8, 2, 9, 111, 70 })
                if (ImGui.Selectable(LifestreamClient.DistrictName(city), city == rule.CaretakerCity))
                { rule.CaretakerCity = city; SaveRule(companyKey, rule); }
            ImGui.EndCombo();
        }
        TraderStyle.HelpText("Caretaker access", "The Resident Caretaker is used in this world's residential district. No company house is required; FC rank and spending permissions still apply.");
    }

    private List<HouseProfile> HousesForWorld(string world) => plugin.Config.Houses.Where(house => IsSameWorld(house, world))
        .OrderBy(house => house.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private static bool IsSameWorld(HouseProfile house, string world) => LifestreamClient.TryParseAddress(house.Address, out var destination)
        && string.Equals(Plugin.DataManager.GetExcelSheet<World>().GetRowOrDefault((uint)destination.World)?.Name.ToString(), world, StringComparison.OrdinalIgnoreCase);

    private static string HouseWorldName(HouseProfile house) => LifestreamClient.TryParseAddress(house.Address, out var destination)
        ? Plugin.DataManager.GetExcelSheet<World>().GetRowOrDefault((uint)destination.World)?.Name.ToString() ?? $"World {destination.World}"
        : "Unrecognized address";

    private static string AddressLabel(HouseProfile house) => LifestreamClient.TryParseAddress(house.Address, out var destination)
        ? $"{LifestreamClient.DistrictName(destination.City)} · Ward {destination.Ward}, Plot {destination.Plot}" : house.Address;

    private string CompanyName(CharacterProfile character)
    {
        var rule = plugin.Config.FuelSettings.Companies.GetValueOrDefault(FuelQueuePlanner.CompanyKey(character));
        return !string.IsNullOrWhiteSpace(rule?.NameOverride) ? rule.NameOverride
            : !string.IsNullOrWhiteSpace(character.FreeCompanyName) ? character.FreeCompanyName
            : character.FreeCompanyId is > 0 ? $"FC {character.FreeCompanyId}"
            : character.FreeCompanyId == 0 ? $"No FC · {character.Name}" : $"FC unknown · {character.Name}";
    }

    private void SaveRule(string key, FuelCompanyRule rule) { plugin.Config.FuelSettings.Companies[key] = rule; plugin.Save(); }
    private static void Enable(CharacterProfile character, bool enabled)
    {
        character.Fuel.Enabled = enabled;
        if (enabled && character.Fuel.BuyBelow == 0 && character.Fuel.TargetQuantity == 0) character.Fuel.ExhaustCredits = true;
    }

    private void MoveCharacter(IReadOnlyList<CharacterProfile> characters, int index, int direction)
    {
        var all = characters.ToList();
        var destination = index + direction;
        if (index < 0 || destination < 0 || destination >= all.Count) return;
        (all[index], all[destination]) = (all[destination], all[index]);
        for (var order = 0; order < all.Count; order++) all[order].Fuel.QueueOrder = order;
        plugin.Save();
    }

    private static bool EditUInt(string label, ref uint value)
    {
        var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!ImGui.InputText(label, ref text, 10, ImGuiInputTextFlags.CharsDecimal)) return false;
        if (text.Length == 0) { value = 0; return true; }
        if (!uint.TryParse(text, out var parsed)) return false;
        value = parsed;
        return true;
    }
}
