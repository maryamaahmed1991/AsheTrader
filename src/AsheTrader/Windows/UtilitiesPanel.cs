using System.Numerics;
using AsheTrader.Core.Utilities;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed class UtilitiesPanel(Plugin plugin)
{
    private string? diagnostics;
    private string filter = "";
    private string cachedFilter = "";
    private int characterPage;
    private long refreshAfter;
    private AsheTrader.Core.CharacterProfile[] characters = [];
    public void Draw()
    {
        if (Interlocked.Exchange(ref diagnostics, null) is { } report) ImGui.SetClipboardText(report);
        var service = plugin.Utilities;
        if (ImGui.BeginChild("UtilitiesBody", new Vector2(0, 0)))
        {
            if (TraderStyle.BeginCard("SaddlebagUnlock"))
            {
                TraderStyle.Guide("Unlock saddlebags", "My Feisty Little Chocobo · one character at a time · this PC");
                TraderStyle.Metric(UiIcon.Person,$"{plugin.Config.UtilityCharacters.Count}","Selected characters");
                TraderStyle.Badge(service.Available ? "QUESTIONABLE AVAILABLE" : "QUESTIONABLE REQUIRED", service.Available ? TraderStyle.Accent : TraderStyle.Gold);
                if (ImGui.CollapsingHeader("Requirements & setup"))
                    ImGui.TextWrapped("Requires level 30 on the active class/job and My Little Chocobo. Eligibility is checked after login. Questionable uses your existing combat and navigation setup.");
                if (!string.IsNullOrEmpty(service.Error)) UiTone.Wrapped(UiTone.Error, service.Error);
                if (service.Run != null) UiTone.Status(service.Run.Status);
                var enableAr = service.HasUnfinishedRun ? service.Run!.EnableAutoRetainerAfterCompletion : plugin.Config.UtilityEnableAutoRetainer;
                if (CompletionOption.Draw(ref enableAr, service.HasUnfinishedRun, false)) { plugin.Config.UtilityEnableAutoRetainer = enableAr; plugin.Save(); }
                CompletionOption.Status(plugin);
                if (service.HasUnfinishedRun)
                {
                    if (service.Active)
                    { if (TraderStyle.ActionButton("Pause")) plugin.QueueAction(() => service.Pause()); }
                    else if (TraderStyle.ActionButton("Resume")) plugin.QueueAction(service.Resume);
                    ImGui.SameLine();
                    if (TraderStyle.ConfirmButton("EndUtility", "End queue", "End the utility queue?", "Stop remaining characters. Completed quests and progress are retained.", "End queue")) plugin.QueueAction(service.End);
                    var run = service.Run!;
                    ImGui.ProgressBar(run.Entries.Count == 0 ? 0 : (float)run.Index / run.Entries.Count, new(-1, 0), $"{run.Index} / {run.Entries.Count} processed");
                }
                else
                {
                    ImGui.BeginDisabled(!service.Available || plugin.Config.UtilityCharacters.Count == 0 || plugin.Workflow.Busy
                        || plugin.Workflow.Run is { Step: not Workflow.CoordinatorStep.Finished } || plugin.FuelQueue.HasUnfinishedRun);
                    if (TraderStyle.PrimaryButton("Start selected characters")) plugin.QueueAction(service.Start);
                    ImGui.EndDisabled();
                }
                if (TraderStyle.ActionButton("Copy diagnostics")) plugin.QueueAction(() => Interlocked.Exchange(ref diagnostics, plugin.Workflow.CaptureDiagnosticReport()));
            }
            TraderStyle.EndCard();
            if (TraderStyle.BeginCard("UtilityCharacters"))
            {
                TraderStyle.Section("Characters", $"{plugin.Config.UtilityCharacters.Count} selected");
                ImGui.BeginDisabled(service.HasUnfinishedRun);
                if (TraderStyle.ActionButton("Refresh AutoRetainer characters")) plugin.QueueAction(plugin.Workflow.RefreshLocalRoster);
                ImGui.SameLine();
                if (TraderStyle.ActionButton("Select All")) { plugin.Config.UtilityCharacters = plugin.Config.Characters.Select(c => c.ContentId).ToHashSet(); plugin.Save(); }
                ImGui.SameLine();
                if (TraderStyle.ActionButton("Select None")) { plugin.Config.UtilityCharacters.Clear(); plugin.Save(); }
                ImGui.EndDisabled();
                if (TraderStyle.SearchField("##UtilitySearch", "Find a character or world…", ref filter)) characterPage = 0;
                if (cachedFilter != filter || Environment.TickCount64 >= refreshAfter)
                {
                    cachedFilter = filter; refreshAfter = Environment.TickCount64 + 1000;
                    characters = plugin.Config.Characters.Where(c => filter.Length == 0 || c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || c.World.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.World).ThenBy(c => c.Name).ToArray();
                }
                TraderStyle.Pagination("UtilityPages", characters.Length, 50, ref characterPage);
                if (characters.Length == 0) TraderStyle.EmptyState("No matching characters", "Refresh from AutoRetainer or change the search.");
                if (ImGui.BeginTable("UtilityRoster", 3, TraderStyle.DataTable))
                {
                    ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 2);
                    ImGui.TableSetupColumn("World"); ImGui.TableSetupColumn("Progress", ImGuiTableColumnFlags.WidthStretch, 2); ImGui.TableHeadersRow();
                    foreach (var character in characters.Skip(characterPage * 50).Take(50))
                    {
                        ImGui.TableNextRow(); ImGui.TableNextColumn();
                        var selected = plugin.Config.UtilityCharacters.Contains(character.ContentId);
                        ImGui.BeginDisabled(service.HasUnfinishedRun);
                        if (ImGui.Checkbox($"{character.Name}##utility{character.ContentId}", ref selected))
                        {
                            if (selected) plugin.Config.UtilityCharacters.Add(character.ContentId); else plugin.Config.UtilityCharacters.Remove(character.ContentId);
                            plugin.Save();
                        }
                        ImGui.EndDisabled();
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(character.World);
                        ImGui.TableNextColumn();
                        var entry = service.Run?.Entries.FirstOrDefault(e => e.CharacterId == character.ContentId);
                        if (entry != null && entry.Result != "Waiting")
                        { UiTone.Wrapped(entry.Result.StartsWith("Skipped") ? UiTone.Warning : UiTone.Good, entry.Result); }
                        else ImGui.TextDisabled(selected ? "Ready to queue" : "—");
                    }
                    ImGui.EndTable();
                }
            }
            TraderStyle.EndCard();
        }
        ImGui.EndChild();
    }
}
