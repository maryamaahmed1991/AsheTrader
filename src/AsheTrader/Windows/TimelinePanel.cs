using System.Numerics;
using AsheTrader.Core.Ui;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed class TimelinePanel(Plugin plugin)
{
    private static readonly string[] Sources = ["All", "Transfers", "Fuel", "Requests", "Invoices", "Owed invoices", "Mannequins", "Utilities"];
    private int revision = -1, page;
    private string filterKey = "";
    private ActivityEntry[] rows = [];
    private ActivityEntry? selected;

    internal ActivityEntry? Draw()
    {
        ActivityEntry? open = null;
        if (ImGui.BeginChild("TimelineContent", Vector2.Zero))
        {
            var service = plugin.ActivityFeed;
            if (service.Current.Count == 0) TraderStyle.StatusLine("All quiet · no task running on this client", TraderStyle.Muted, UiIcon.Check);
            foreach (var task in service.Current)
            {
                ImGui.PushID(task.Key);
                TraderStyle.Badge(ActivityTimeline.Label(task.State), Tone(task.State)); ImGui.SameLine();
                if (TraderStyle.SmallAction(task.Title + " →")) open = task;
                ImGui.TextWrapped(task.Detail);
                ImGui.PopID();
            }
            ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
            var preferences = plugin.Config.Notifications;
            var query = preferences.Search;
            var source = Array.IndexOf(Sources, preferences.Source); if (source < 0) source = 0;
            var important = preferences.ImportantOnly;
            var changed = TraderStyle.SearchField("##TimelineSearch", "Search activity…", ref query);
            ImGui.SetNextItemWidth(TraderStyle.Px(160));
            changed |= ImGui.Combo("##TimelineSource", ref source, Sources, Sources.Length);
            TraderStyle.NextAction(190); changed |= ImGui.Checkbox("Highlights only", ref important);
            if (changed)
            {
                preferences.Search = query; preferences.Source = Sources[source]; preferences.ImportantOnly = important;
                page = 0; plugin.Save();
            }
            if (ImGui.CollapsingHeader("Notifications")) DrawNotificationOptions(plugin);
            ImGui.TextDisabled("This client's observed history · newest first · latest 1,000 milestones");
            TraderStyle.Tooltip("Shared store events appear after their existing store view refreshes. This page does not add background API polling. Live tasks and local run histories are collected automatically.");
            if (service.Timeline.Error.Length > 0) UiTone.Wrapped(TraderStyle.Gold, service.Timeline.Error);
            var key = query + "|" + source + "|" + important;
            if (revision != service.Timeline.Revision || filterKey != key)
            {
                revision = service.Timeline.Revision; filterKey = key;
                rows = service.Timeline.Entries.Where(e => (source == 0 || e.Source == Sources[source])
                    && (!important || ActivityTimeline.Important(e.State))
                    && (query.Length == 0 || (e.Title + " " + e.Detail + " " + e.Source).Contains(query, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(e => e.At).ToArray();
            }
            TraderStyle.Pagination("TimelinePages", rows.Length, 50, ref page);
            if (rows.Length == 0) TraderStyle.EmptyState("No matching activity", "Run a task or adjust your filters. Completed work will appear here automatically.");
            else if (ImGui.BeginTable("TimelineRows", 3, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, TraderStyle.ListHeight(selected == null ? 24 : 190, 120, 420))))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(130));
                ImGui.TableSetupColumn("Activity", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(180));
                ImGui.TableHeadersRow();
                foreach (var entry in rows.Skip(page * 50).Take(50))
                {
                    ImGui.PushID(entry.Key + entry.At.ToString("O")); ImGui.TableNextRow(); ImGui.TableNextColumn();
                    ImGui.TextUnformatted(entry.At.ToLocalTime().ToString("MMM d · HH:mm:ss"));
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable(entry.Title, selected == entry, ImGuiSelectableFlags.SpanAllColumns)) selected = entry;
                    TraderStyle.Tooltip(entry.Source + " · " + entry.Detail);
                    ImGui.TableNextColumn(); ImGui.TextColored(Tone(entry.State), ActivityTimeline.Label(entry.State)); ImGui.PopID();
                }
                ImGui.EndTable();
            }
            if (selected is { } detail)
            {
                ImGui.Spacing(); TraderStyle.Section(detail.Title, detail.Source + " · " + detail.At.ToLocalTime().ToString("g"));
                ImGui.TextWrapped(detail.Detail);
                if (TraderStyle.PrimaryButton("Open " + detail.Source.ToLowerInvariant())) open = detail;
                TraderStyle.NextAction(110);
                if (TraderStyle.SecondaryButton("Close details")) selected = null;
            }
        }
        ImGui.EndChild();
        return open;
    }

    internal static Vector4 Tone(ActivityState state) => state switch
    {
        ActivityState.Attention => TraderStyle.Danger,
        ActivityState.Paused or ActivityState.Shortfall => TraderStyle.Gold,
        ActivityState.Completed or ActivityState.PaymentReady => TraderStyle.Success,
        ActivityState.Working or ActivityState.Recovering or ActivityState.Invoice => TraderStyle.Accent,
        _ => TraderStyle.Muted,
    };

    internal static void DrawNotificationOptions(Plugin plugin)
    {
        ImGui.TextWrapped("Optional in-game Dalamud notifications on this client. Existing history is not announced again on startup.");
        var p = plugin.Config.Notifications;
        var completion = p.NotifyCompletion; var attention = p.NotifyAttention; var invoices = p.NotifyInvoices;
        var changed = TraderStyle.Toggle("Job completed", ref completion);
        changed |= TraderStyle.Toggle("Needs attention or finished with a shortfall", ref attention);
        changed |= TraderStyle.Toggle("Invoice issued or payment listing ready", ref invoices);
        if (changed) { p.NotifyCompletion = completion; p.NotifyAttention = attention; p.NotifyInvoices = invoices; plugin.Save(); }
    }
}
