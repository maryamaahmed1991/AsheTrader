using System.Globalization;
using System.Numerics;
using AsheTrader.Core;
using AsheTrader.Workflow;
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;

namespace AsheTrader.Windows;

public sealed partial class WorkflowPanel
{
    private string scheduleName = "";
    private string scheduleDate = DateTime.Now.AddHours(1).ToString("yyyy-MM-dd");
    private string scheduleTime = DateTime.Now.AddHours(1).ToString("HH:mm");
    private string scheduleZone = TimeZoneInfo.Local.Id;
    private int recurrence;
    private int catchUpMinutes = 60;
    private Guid scheduleJob;
    private Guid? editSchedule;
    private Guid? deleteSchedule;
    private Guid selectedReceipt;
    internal void OpenReceipt(Guid id) { selectedReceipt = id; historySearch = ""; historyIssuesOnly = false; historyPage = 0; }
    private string historySearch = "";
    private bool historyIssuesOnly;
    private bool showScheduleEditor;
    private static readonly string[] ScheduleRepeats = ["Once", "Every day", "Every week (same weekday)"];
    private IReadOnlyList<TradeReceipt>? historySource;
    private TradeReceipt[] historyRows = [];
    private string historyQuery = "";
    private bool historyIssues;
    private int historyPage;
    private string scheduleFilter = "";
    private int schedulePage;

    public void DrawSchedules()
    {
        if (ImGui.BeginChild("SchedulesPage", Vector2.Zero))
        {
            if (!CoordinatorRole) { ImGui.TextWrapped("Manage schedules on the coordinator PC."); }
            else
            {
                TraderStyle.Badge(Service.SchedulesSuspended ? "Paused" : "Automatic", Service.SchedulesSuspended ? UiTone.Warning : UiTone.Good);
                TraderStyle.NextAction(Service.SchedulesSuspended ? "Resume schedules" : "Pause schedules");
                if (TraderStyle.ActionButton(Service.SchedulesSuspended ? "Resume schedules" : "Pause schedules"))
                    plugin.QueueAction(() => { if (Service.SchedulesSuspended) Service.ResumeSchedules(); else Service.SuspendSchedules(); });
                UiTone.Status(Service.ScheduleStatus);
                if (Service.HasInterruptedScheduledStart && TraderStyle.ConfirmButton("DiscardStart", "Discard interrupted start…", "Discard this scheduled start?", "The interrupted start will not be retried. Existing jobs and completed history are retained.", "Discard start")) plugin.QueueAction(Service.DiscardScheduledStart);
                ImGui.Spacing();
                ImGui.BeginDisabled(Settings.Jobs.Count == 0);
                if (TraderStyle.PrimaryButton("+ New schedule"))
                {
                    editSchedule = null; scheduleName = ""; scheduleJob = SelectedJob?.Definition.Id ?? Guid.Empty;
                    scheduleDate = DateTime.Now.AddHours(1).ToString("yyyy-MM-dd"); scheduleTime = DateTime.Now.AddHours(1).ToString("HH:mm");
                    scheduleZone = TimeZoneInfo.Local.Id; recurrence = 0; catchUpMinutes = 60; showScheduleEditor = true;
                }
                ImGui.EndDisabled(); TraderStyle.Tooltip(Settings.Jobs.Count == 0 ? "Create a transfer job first." : "Create a schedule from a saved job.");
                TraderStyle.Guide("Upcoming & saved", "Missed occurrences are skipped after their catch-up window; old runs are never replayed as a backlog.");
                if (Service.Schedules.Count == 0) TraderStyle.EmptyState("No schedules yet", "Save a transfer job, then choose New schedule.");
                if (TraderStyle.SearchField("##ScheduleFilter", "Find a schedule or saved job…", ref scheduleFilter)) schedulePage = 0;
                var schedules = Service.Schedules.Where(s => s.Name.Contains(scheduleFilter, StringComparison.OrdinalIgnoreCase) || s.Job.Definition.Name.Contains(scheduleFilter, StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.NextDue ?? DateTimeOffset.MaxValue).ToArray();
                TraderStyle.Pagination("SchedulePages", schedules.Length, 25, ref schedulePage);
                foreach (var schedule in schedules.Skip(schedulePage * 25).Take(25))
                {
                    ImGui.PushID(schedule.Id.ToString());
                    var enabled = schedule.Enabled;
                    ImGui.BeginDisabled(schedule.NextDue == null);
                    if (TraderStyle.Toggle("##Enabled", ref enabled)) { var value = enabled; plugin.QueueAction(() => Service.SetScheduleEnabled(schedule.Id, value)); }
                    ImGui.EndDisabled();
                    var next = schedule.NextDue is { } at ? TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById(schedule.Timing.TimeZoneId)).ToString("ddd dd MMM HH:mm zzz") : "No future run";
                    ImGui.SameLine(); ImGui.TextWrapped(next);
                    if (ImGui.CollapsingHeader($"{schedule.Name}###ScheduleDetails"))
                    {
                        ImGui.TextWrapped($"{schedule.Timing.Recurrence} · {schedule.Timing.TimeZoneId} · catch-up {schedule.Timing.CatchUpMinutes} min");
                        ImGui.TextWrapped(schedule.LastResult);
                        foreach (var item in schedule.Job.ItemDefinitions)
                        {
                            UiTone.Wrapped(UiTone.Info, $"{ItemName(item.ItemId)}{(item.HighQuality ? " HQ" : "")} · {ModeName(item.QuantityMode)}");
                            foreach (var recipient in item.Recipients) ImGui.TextWrapped($"  {CharacterName(recipient.CharacterId)}: {recipient.Quantity?.ToString("N0") ?? "remaining available stock"}");
                        }
                        if (TraderStyle.SmallAction("Edit timing"))
                        {
                            showScheduleEditor = true; ImGui.SetScrollY(0);
                            editSchedule = schedule.Id; scheduleName = schedule.Name; scheduleDate = schedule.Timing.LocalStart.ToString("yyyy-MM-dd");
                            scheduleTime = schedule.Timing.LocalStart.ToString("HH:mm"); scheduleZone = schedule.Timing.TimeZoneId;
                            recurrence = (int)schedule.Timing.Recurrence; catchUpMinutes = schedule.Timing.CatchUpMinutes;
                        }
                        TraderStyle.NextAction("Remove schedule"); if (TraderStyle.SmallAction("Remove schedule")) deleteSchedule = schedule.Id;
                        if (deleteSchedule == schedule.Id)
                        {
                            ImGui.TextWrapped("Remove future starts? An existing run and its history are retained.");
                            if (TraderStyle.SmallAction("Confirm removal")) { plugin.QueueAction(() => Service.RemoveSchedule(schedule.Id)); deleteSchedule = null; }
                            TraderStyle.NextAction("Keep schedule"); if (TraderStyle.SmallAction("Keep schedule")) deleteSchedule = null;
                        }
                    }
                    ImGui.PopID();
                }
                DrawScheduleEditor();
            }
        }
        ImGui.EndChild();
    }

    private void DrawScheduleEditor()
    {
        if (showScheduleEditor) { ImGui.OpenPopup("Schedule###ScheduleEditor"); showScheduleEditor = false; }
        TraderStyle.DialogSize(580, 690);
        if (!ImGui.BeginPopupModal("Schedule###ScheduleEditor", ImGuiWindowFlags.NoResize)) return;
        var existing = Service.Schedules.FirstOrDefault(s => s.Id == editSchedule);
        var job = existing?.Job ?? Settings.Jobs.FirstOrDefault(j => j.Definition.Id == scheduleJob) ?? Settings.Jobs.FirstOrDefault();
        TransferScheduleTiming? timing = null;
        var footerLabel = editSchedule.HasValue ? "Save timing" : "Create enabled schedule";
        var footerWidth = ImGui.CalcTextSize(footerLabel).X + ImGui.CalcTextSize("Cancel").X + TraderStyle.Px(110);
        ImGui.BeginChild("ScheduleFields", new(0, -TraderStyle.Px(ImGui.GetContentRegionAvail().X >= footerWidth ? 68 : 116)));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        TraderStyle.Guide(editSchedule.HasValue ? "Edit schedule timing" : "Schedule a saved job", "The saved item and character rules are copied into this schedule. Catch-up determines how late an occurrence can start. Zero skips missed runs; a one-minute start tolerance applies.");

        ImGui.BeginDisabled(editSchedule.HasValue);
        TraderStyle.FieldLabel("Saved job");
        if (ImGui.BeginCombo("##SavedJob", job?.Definition.Name ?? "Create a job first"))
        {
            foreach (var candidate in Settings.Jobs)
                if (ImGui.Selectable(candidate.Definition.Name + "##" + candidate.Definition.Id, candidate == job)) { scheduleJob = candidate.Definition.Id; job = candidate; }
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();
        TraderStyle.FieldLabel("Schedule name"); ImGui.InputText("##ScheduleName", ref scheduleName, 120);
        if (ImGui.BeginTable("ScheduleStart", ImGui.GetContentRegionAvail().X >= TraderStyle.Px(380) ? 2 : 1, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextColumn(); TraderStyle.FieldLabel("Date (YYYY-MM-DD)"); ImGui.InputText("##ScheduleDate", ref scheduleDate, 16);
            ImGui.TableNextColumn(); TraderStyle.FieldLabel("Time (24-hour HH:mm)"); ImGui.InputText("##ScheduleTime", ref scheduleTime, 8);
            ImGui.EndTable();
        }
        TraderStyle.FieldLabel("Time zone"); ImGui.InputText("##TimeZone", ref scheduleZone, 120);
        if (TraderStyle.SmallAction("Use this PC's time zone")) scheduleZone = TimeZoneInfo.Local.Id;
        TraderStyle.NextAction("Use UTC"); if (TraderStyle.SmallAction("Use UTC")) scheduleZone = TimeZoneInfo.Utc.Id;
        TraderStyle.FieldLabel("Repeat"); ImGui.Combo("##Repeat", ref recurrence, ScheduleRepeats, ScheduleRepeats.Length);
        TraderStyle.FieldLabel("Catch-up window (minutes)");
        ImGui.InputInt("##CatchUpWindow", ref catchUpMinutes);
        catchUpMinutes = Math.Clamp(catchUpMinutes, 0, 1440);
        timing = ReadScheduleTiming(out var validation);
        if (timing != null)
            UiTone.Wrapped(UiTone.Info, $"First start: {TimeZoneInfo.ConvertTime(timing.First(), TimeZoneInfo.FindSystemTimeZoneById(timing.TimeZoneId)):yyyy-MM-dd HH:mm zzz}. Both PCs must be online.");
        else UiTone.Wrapped(UiTone.Warning, validation);
        UiTone.Wrapped(TraderStyle.Muted, "Pauses AR Multi on both PCs, waits for current AR work, then runs the transfer and enables AR Multi. Paused or unfinished jobs block the queue.");
        ImGui.PopTextWrapPos(); ImGui.EndChild();
        ImGui.Separator();
        ImGui.BeginDisabled(job == null || timing == null);
        if (TraderStyle.PrimaryButton(footerLabel))
        {
            var snapshot = job == null ? null : JsonConvert.DeserializeObject<SavedTransferJob>(JsonConvert.SerializeObject(job));
            var name = scheduleName; var id = editSchedule;
            plugin.QueueAction(() => { if (id.HasValue) Service.EditScheduleTiming(id.Value, timing!, name); else Service.AddSchedule(snapshot!, timing!, name); });
            editSchedule = null; ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        TraderStyle.NextAction("Cancel"); if (TraderStyle.ActionButton("Cancel")) { editSchedule = null; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }

    private TransferScheduleTiming? ReadScheduleTiming(out string error)
    {
        try
        {
            if (!DateTime.TryParseExact(scheduleDate + " " + scheduleTime, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw new ArgumentException("Enter a valid date and 24-hour time.");
            var value = new TransferScheduleTiming { LocalStart = date, TimeZoneId = scheduleZone.Trim(), Recurrence = (TransferRecurrence)recurrence, CatchUpMinutes = catchUpMinutes };
            value.Validate(); error = ""; return value;
        }
        catch (Exception e) { error = e.Message; return null; }
    }

    public void DrawPastTrades()
    {
        if (ImGui.BeginChild("PastTradesPage", Vector2.Zero))
        {
            TraderStyle.SearchField("##HistorySearch", "Search job, schedule, character or item…", ref historySearch);
            TraderStyle.Toggle("Issues only", ref historyIssuesOnly);
            TraderStyle.NextAction(28);
            TraderStyle.Help("HistoryScope", "Transfer history", "Stored on the coordinator PC. Totals count final deliveries, not relay hops. Issues includes ended runs, shortages and skips.");
            if (Service.TradeHistory.Error.Length != 0) UiTone.Wrapped(UiTone.Error, Service.TradeHistory.Error);
            if (Service.TradeHistoryError.Length != 0) UiTone.Wrapped(UiTone.Error, Service.TradeHistoryError);
            if (!ReferenceEquals(historySource, Service.TradeHistory.Records) || historyQuery != historySearch || historyIssues != historyIssuesOnly)
            {
                if (historyQuery != historySearch || historyIssues != historyIssuesOnly) historyPage = 0;
                historySource = Service.TradeHistory.Records; historyQuery = historySearch; historyIssues = historyIssuesOnly;
                historyRows = Service.TradeHistory.Records.Where(r => (!historyIssuesOnly || r.Outcome != "Completed")
                    && (historySearch.Length == 0 || (r.Name + " " + r.Schedule + " " + string.Join(" ", r.Characters.Values) + " " + string.Join(" ", r.Items.Select(i => ItemName(i.ItemId))))
                        .Contains(historySearch, StringComparison.OrdinalIgnoreCase))).ToArray();
            }
            if (historyRows.Length == 0) TraderStyle.EmptyState("No matching trades", "Finished and safely ended transfers appear here. Try a different search or turn off the issues filter.");
            TraderStyle.Pagination("TradeHistory", historyRows.Length, 25, ref historyPage);
            var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(620);
            if (historyRows.Length > 0 && ImGui.BeginTable("Receipts", wide ? 4 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY,
                    new(0, TraderStyle.ListHeight(selectedReceipt == Guid.Empty ? 32 : 220, 150, 340))))
            {
                ImGui.TableSetupScrollFreeze(0, 1); ImGui.TableSetupColumn("Job", ImGuiTableColumnFlags.WidthStretch, 2);
                ImGui.TableSetupColumn("Delivered");
                if (wide) { ImGui.TableSetupColumn("Result"); ImGui.TableSetupColumn("Finished", ImGuiTableColumnFlags.WidthStretch, 1.5f); }
                ImGui.TableHeadersRow();
                foreach (var row in historyRows.Skip(historyPage * 25).Take(25))
                {
                    ImGui.TableNextRow(); ImGui.TableNextColumn();
                    if (ImGui.Selectable(row.Name + "##" + row.Id, selectedReceipt == row.Id, ImGuiSelectableFlags.SpanAllColumns)) selectedReceipt = row.Id;
                    TraderStyle.Tooltip(row.Name + " · " + row.Outcome);
                    if (!wide) ImGui.TextWrapped($"{row.EndedAt.ToLocalTime():g} · {row.Outcome}");
                    ImGui.TableNextColumn(); ImGui.TextColored(TraderStyle.Accent, $"{row.Items.Aggregate(0UL, (sum, item) => sum + item.Delivered):N0}");
                    if (wide)
                    {
                        ImGui.TableNextColumn(); ImGui.TextColored(row.Outcome == "Completed" ? TraderStyle.Success : TraderStyle.Gold, row.Outcome);
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(row.EndedAt.ToLocalTime().ToString("g"));
                    }
                }
                ImGui.EndTable();
            }
            if (historyRows.FirstOrDefault(r => r.Id == selectedReceipt) is { } receipt)
            {
                ImGui.Separator(); ImGui.PushID(receipt.Id.ToString());
                if (TraderStyle.SmallAction("Close receipt")) selectedReceipt = Guid.Empty;
                TraderStyle.Section(receipt.Name);
                TraderStyle.Badge(receipt.Outcome, receipt.Outcome == "Completed" ? UiTone.Good : UiTone.Warning);
                ImGui.TextWrapped(receipt.Detail);
                ImGui.TextWrapped($"Started: {receipt.StartedAt?.ToLocalTime().ToString("g") ?? "not recorded (older run)"} · Ended: {receipt.EndedAt.ToLocalTime():g}");
                if (receipt.Schedule.Length > 0) ImGui.TextWrapped("Schedule: " + receipt.Schedule);
                if (TraderStyle.SmallAction("Copy detailed receipt")) ImGui.SetClipboardText(JsonConvert.SerializeObject(receipt, Formatting.Indented));
                foreach (var item in receipt.Items)
                {
                    ImGui.Separator();
                    UiTone.Wrapped(UiTone.Info, $"{ItemName(item.ItemId)}{(item.HighQuality ? " HQ" : "")} — {item.Delivered:N0} delivered / {item.Planned:N0} planned");
                    ImGui.TextWrapped($"Request: {ModeName(item.Mode)} · unavailable at planning: {item.Shortage:N0}");
                    foreach (var recipient in item.Requested)
                    {
                        var actual = receipt.Movements.Where(m => m.FinalDelivery && m.Receiver == recipient.CharacterId && m.ItemId == item.ItemId && m.HighQuality == item.HighQuality).Sum(m => (decimal)m.Quantity);
                        ImGui.TextWrapped($"{ReceiptCharacter(receipt, recipient.CharacterId)} · requested {recipient.Quantity?.ToString("N0") ?? "all remaining"} · delivered {actual:N0}");
                    }
                    foreach (var pair in item.Withdrawn.Where(p => p.Value > 0)) ImGui.TextWrapped($"Retainer pickup · {ReceiptCharacter(receipt, pair.Key)} · {pair.Value:N0}");
                    foreach (var pair in item.Deposited.Where(p => p.Value > 0)) ImGui.TextWrapped($"Retainer deposit · {ReceiptCharacter(receipt, pair.Key)} · {pair.Value:N0}");
                }
                if (ImGui.TreeNode("Confirmed trade movements"))
                {
                    foreach (var m in receipt.Movements.OrderBy(m => m.At))
                        ImGui.TextWrapped($"{m.At?.ToLocalTime():HH:mm:ss} · {ReceiptCharacter(receipt, m.Sender)} → {ReceiptCharacter(receipt, m.Receiver)} · {ItemName(m.ItemId)}{(m.HighQuality ? " HQ" : "")} × {m.Quantity:N0} · {(m.FinalDelivery ? "delivery" : "relay")}");
                    ImGui.TreePop();
                }
                if (receipt.Notes.Count > 0 && ImGui.TreeNode("Interruptions & notes"))
                { foreach (var n in receipt.Notes) ImGui.TextWrapped($"{n.At.ToLocalTime():g} · {n.Message}"); ImGui.TreePop(); }
                ImGui.PopID();
            }
            else if (historyRows.Length > 0) ImGui.TextDisabled("Select a run to see its items, recipients and recorded movements.");
        }
        ImGui.EndChild();
    }

    private static string ReceiptCharacter(TradeReceipt receipt, ulong id) => receipt.Characters.GetValueOrDefault(id, $"Character {id}");
}
