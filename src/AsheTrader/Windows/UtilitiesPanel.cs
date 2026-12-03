using System.Numerics;
using AsheTrader.Core.Utilities;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed class UtilitiesPanel(Plugin plugin)
{
    private string? diagnostics;
    private string filter = "";
    private string cachedFilter = "";
    private bool selectedOnly;
    private int characterPage;
    private long refreshAfter;
    private AsheTrader.Core.CharacterProfile[] characters = [];
    public void Draw()
    {
        if (ImGui.BeginChild("UtilitiesPage", Vector2.Zero)) DrawContents();
        ImGui.EndChild();
    }

    private void DrawContents()
    {
        if (Interlocked.Exchange(ref diagnostics, null) is { } report) ImGui.SetClipboardText(report);
        var service = plugin.Utilities;
        TraderStyle.Section("Unlock saddlebags");
        TraderStyle.HelpText("Quest requirements", "Runs My Feisty Little Chocobo on this client. Requires level 30 on the active class/job and My Little Chocobo. Eligibility is checked after login; completed and ineligible characters are skipped. Questionable uses your existing combat and navigation setup.");
        var blocked = !service.Available ? "Enable Questionable to run this queue."
            : plugin.Config.UtilityCharacters.Count == 0 ? "Choose at least one character below."
            : plugin.Workflow.Busy || plugin.Workflow.Run is { Step: not Workflow.CoordinatorStep.Finished } || plugin.FuelQueue.HasUnfinishedRun
                || plugin.Trader.IsRunning || plugin.Listings.Busy ? "Finish the current task before starting this queue." : "";
        if (service.HasUnfinishedRun)
        {
            TraderStyle.Badge(service.Active ? "Running" : "Paused", service.Active ? TraderStyle.Success : TraderStyle.Gold);
            UiTone.Status(service.Run!.Status);
            if (TraderStyle.PrimaryButton(service.Active ? "Pause queue" : "Resume queue"))
                plugin.QueueAction(() => { if (service.Active) service.Pause(); else service.Resume(); });
            TraderStyle.NextAction("End queue");
            if (TraderStyle.ConfirmButton("EndUtility", "End queue", "End the utility queue?", "Stop remaining characters. Completed quests and progress are retained.", "End queue")) plugin.QueueAction(service.End);
            var run = service.Run!;
            ImGui.ProgressBar(run.Entries.Count == 0 ? 0 : (float)run.Index / run.Entries.Count, new(-1, 0), $"{run.Index} / {run.Entries.Count} processed");
        }
        else
        {
            ImGui.BeginDisabled(blocked.Length > 0);
            if (TraderStyle.PrimaryButton($"Start {plugin.Config.UtilityCharacters.Count} characters")) plugin.QueueAction(service.Start);
            ImGui.EndDisabled(); TraderStyle.Tooltip(blocked.Length > 0 ? blocked : "Logs into each selected character and checks eligibility before starting the quest.");
        }
        TraderStyle.NextAction("Queue options");
        if (TraderStyle.SecondaryButton("Queue options")) ImGui.OpenPopup("UtilityOptions");
        TraderStyle.DialogSize(520, 320);
        if (ImGui.BeginPopup("UtilityOptions"))
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
            TraderStyle.Section("After completion");
            var enableAr = service.HasUnfinishedRun ? service.Run!.EnableAutoRetainerAfterCompletion : plugin.Config.UtilityEnableAutoRetainer;
            if (CompletionOption.Draw(ref enableAr, service.HasUnfinishedRun, false)) { plugin.Config.UtilityEnableAutoRetainer = enableAr; plugin.Save(); }
            CompletionOption.Status(plugin);
            if (TraderStyle.ActionButton("Copy diagnostics")) plugin.QueueAction(() => Interlocked.Exchange(ref diagnostics, plugin.Workflow.CaptureDiagnosticReport()));
            ImGui.PopTextWrapPos(); ImGui.EndPopup();
        }
        if (!service.HasUnfinishedRun && blocked.Length > 0) UiTone.Wrapped(TraderStyle.Muted, blocked);
        if (!string.IsNullOrEmpty(service.Error)) UiTone.Wrapped(UiTone.Error, service.Error);
        ImGui.Separator();
        if (TraderStyle.SearchField("##UtilitySearch", "Find a character or world…", ref filter)) characterPage = 0;
        if (TraderStyle.Toggle("Selected only", ref selectedOnly)) characterPage = 0;
        if (cachedFilter != filter || Environment.TickCount64 >= refreshAfter)
        {
            cachedFilter = filter; refreshAfter = Environment.TickCount64 + 1000;
            characters = plugin.Config.Characters.Where(c => c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || c.World.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => c.World).ThenBy(c => c.Name).ToArray();
        }
        var visible = selectedOnly ? characters.Where(c => plugin.Config.UtilityCharacters.Contains(c.ContentId)).ToArray() : characters;
        ImGui.BeginDisabled(service.HasUnfinishedRun);
        if (TraderStyle.SmallAction("Refresh roster")) { plugin.QueueAction(plugin.Workflow.RefreshLocalRoster); refreshAfter = 0; }
        TraderStyle.NextAction("Select matching");
        if (TraderStyle.SmallAction("Select matching")) { plugin.Config.UtilityCharacters.UnionWith(visible.Select(c => c.ContentId)); plugin.Save(); }
        TraderStyle.NextAction("Clear matching");
        if (TraderStyle.SmallAction("Clear matching")) { plugin.Config.UtilityCharacters.ExceptWith(visible.Select(c => c.ContentId)); plugin.Save(); }
        TraderStyle.Tooltip("Only changes matching characters. Hidden selections are kept.");
        ImGui.EndDisabled();
        TraderStyle.StatusLine($"{plugin.Config.UtilityCharacters.Count} selected · {visible.Length} shown", TraderStyle.Muted, UiIcon.Person);
        TraderStyle.Pagination("UtilityPages", visible.Length, 50, ref characterPage);
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(590);
        if (visible.Length == 0) TraderStyle.EmptyState("No matching characters", "Refresh from AutoRetainer or change the search and selection filter.");
        else if (ImGui.BeginTable("UtilityRoster", wide ? 3 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, Math.Max(TraderStyle.Px(120), ImGui.GetContentRegionAvail().Y))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 2);
            if (wide) ImGui.TableSetupColumn("World");
            ImGui.TableSetupColumn("Progress", ImGuiTableColumnFlags.WidthStretch, 2); ImGui.TableHeadersRow();
            foreach (var character in visible.Skip(characterPage * 50).Take(50))
            {
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                var selected = plugin.Config.UtilityCharacters.Contains(character.ContentId);
                ImGui.BeginDisabled(service.HasUnfinishedRun);
                if (ImGui.Checkbox($"{character.Name}##utility{character.ContentId}", ref selected))
                { if (selected) plugin.Config.UtilityCharacters.Add(character.ContentId); else plugin.Config.UtilityCharacters.Remove(character.ContentId); plugin.Save(); }
                ImGui.EndDisabled();
                if (wide) ImGui.TableNextColumn();
                ImGui.TextUnformatted(character.World);
                ImGui.TableNextColumn();
                var entry = service.Run?.Entries.FirstOrDefault(e => e.CharacterId == character.ContentId);
                if (entry != null && entry.Result != "Waiting") UiTone.Wrapped(entry.Result.StartsWith("Completed") ? UiTone.Good : UiTone.Info, entry.Result);
                else ImGui.TextDisabled(selected ? "Selected · checked on login" : "—");
            }
            ImGui.EndTable();
        }
    }
}
