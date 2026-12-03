using System.Numerics;
using AsheTrader.Workflow;
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;

namespace AsheTrader.Windows;

public sealed partial class WorkflowPanel
{
    private RunPreviewResult? runPreview;
    private long previewRefreshAt;
    private string previewSignature = "";
    private int previewPage, selectedRoute;

    private void DrawRunPreview(SavedTransferJob job, bool canScan)
    {
        TraderStyle.Guide("Route preview", "Cached estimate. No login or travel required. These are routes funded by Allagan Tools caches and AutoRetainer capacity hints, not a reservation or a promise of current stock. Actual logins, capacity, recipient priority and mixed-item batching determine the execution order; full relays deliver before collecting again.");
        var scanning = Service.Run is { DiscoveryOnly: true, Step: not CoordinatorStep.Finished };
        ImGui.BeginDisabled(!canScan || scanning);
        if (TraderStyle.SecondaryButton(scanning ? "Reading inventories…" : "Refresh preview"))
        { plugin.QueueAction(() => Service.StartWhenReady(job, true)); runPreview = null; previewSignature = ""; }
        ImGui.EndDisabled();
        if (scanning)
        {
            ImGui.TextWrapped(Service.Status);
            TraderStyle.HelpText("Preview paused?", "Open Transfers → Activity for recovery controls and diagnostics. The preview only reads cached inventories.");
            return;
        }
        if (Environment.TickCount64 >= previewRefreshAt)
        {
            previewRefreshAt = Environment.TickCount64 + 1000;
            var signature = JsonConvert.SerializeObject(job.ItemDefinitions) + Service.Run?.RunId + Service.Run?.Step;
            if (signature != previewSignature)
            {
                previewSignature = signature;
                runPreview = Service.BuildRunPreview(job);
                previewPage = selectedRoute = 0;
            }
        }
        if (runPreview == null) return;
        var preview = runPreview;
        if (preview.Routes.Length > 0)
        {
            var people = preview.Routes.SelectMany(r => new[] { r.Provider, r.Relay ?? r.Recipient, r.Recipient }).Distinct().Count();
            TraderStyle.StatusLine($"{people} characters · {preview.Routes.Select(r => r.World).Distinct().Count()} worlds · {preview.Routes.Select(r => r.DataCenter).Distinct().Count()} DCs · {preview.Routes.Count(r => r.Relay.HasValue)} relays", TraderStyle.Muted, UiIcon.Pin);
            UiTone.Wrapped(TraderStyle.Muted, preview.RetrievedAt.HasValue ? $"Oldest cache: {preview.RetrievedAt.Value.ToLocalTime():g}" : "Cache age unknown");
            var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(640);
            TraderStyle.Pagination("RoutePreviewPages", preview.Routes.Length, 20, ref previewPage);
            if (ImGui.BeginTable("PreviewRoutes", wide ? 3 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, TraderStyle.Px(190))))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Provider", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Recipient", ImGuiTableColumnFlags.WidthStretch);
                if (wide) ImGui.TableSetupColumn("Collection", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableHeadersRow();
                for (var i = previewPage * 20; i < Math.Min(preview.Routes.Length, (previewPage + 1) * 20); i++)
                {
                    var route = preview.Routes[i]; ImGui.PushID(i); ImGui.TableNextRow(); ImGui.TableNextColumn();
                    if (ImGui.Selectable(CharacterName(route.Provider), selectedRoute == i, ImGuiSelectableFlags.SpanAllColumns)) selectedRoute = i;
                    TraderStyle.Tooltip(CharacterName(route.Provider));
                    if (!wide) UiTone.Wrapped(TraderStyle.Muted, route.World + " · " + route.DataCenter);
                    ImGui.TableNextColumn(); ImGui.TextWrapped(CharacterName(route.Recipient));
                    if (wide) { ImGui.TableNextColumn(); ImGui.TextWrapped(route.World + " · " + route.DataCenter); }
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            var selected = preview.Routes[Math.Clamp(selectedRoute, 0, preview.Routes.Length - 1)];
            DrawRouteNodes(selected);
            ImGui.TextWrapped(selected.Travel);
            TraderStyle.HelpText("Why this route?", selected.RelayReason);
            foreach (var item in selected.Items)
            {
                ItemIcons.Draw(item.ItemId, item.HighQuality);
                ImGui.TextWrapped($"{ItemName(item.ItemId)}{(item.HighQuality ? " HQ" : "")} × {item.Quantity:N0}");
            }
        }
        if (preview.Notes.Length > 0 && (preview.Routes.Length == 0 || ImGui.CollapsingHeader($"Unknowns & shortfalls ({preview.Notes.Length})")))
            foreach (var note in preview.Notes.Take(30)) UiTone.Wrapped(UiTone.Warning, note);
    }

    private void DrawRouteNodes(RunPreviewRoute route)
    {
        var ids = route.Relay.HasValue ? new[] { route.Provider, route.Relay.Value, route.Recipient } : new[] { route.Provider, route.Recipient };
        var labels = route.Relay.HasValue ? new[] { "Provider", "Relay", "Recipient" } : new[] { "Provider", "Recipient" };
        var width = ImGui.GetContentRegionAvail().X;
        if (width < TraderStyle.Px(520))
        {
            for (var i = 0; i < ids.Length; i++)
                TraderStyle.StatusLine(labels[i] + " · " + CharacterName(ids[i]), i == ids.Length - 1 ? TraderStyle.Accent : TraderStyle.Text, UiIcon.Person);
            return;
        }
        var p = ImGui.GetCursorScreenPos(); var step = width / ids.Length;
        var draw = ImGui.GetWindowDrawList();
        var y = p.Y + TraderStyle.Px(18);
        draw.AddLine(new(p.X + step * .5f, y), new(p.X + width - step * .5f, y), ImGui.GetColorU32(TraderStyle.Border), TraderStyle.Px(1));
        for (var i = 0; i < ids.Length; i++)
        {
            var center = new Vector2(p.X + step * (i + .5f), y);
            draw.AddCircleFilled(center, TraderStyle.Px(12), ImGui.GetColorU32(TraderStyle.Elevated));
            TraderStyle.DrawIcon(UiIcon.Person, center, TraderStyle.Accent, 7);
        }
        ImGui.Dummy(new(width, TraderStyle.Px(36)));
        if (!ImGui.BeginTable("RouteNodes", ids.Length, ImGuiTableFlags.SizingStretchSame)) return;
        for (var i = 0; i < ids.Length; i++)
        { ImGui.TableNextColumn(); ImGui.TextDisabled(labels[i]); ImGui.TextWrapped(CharacterName(ids[i])); }
        ImGui.EndTable();
    }
}
