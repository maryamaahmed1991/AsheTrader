using AsheTrader.Core;
using AsheTrader.Core.Store;
using AsheTrader.Core.Ui;
using AsheTrader.Integrations;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private StoreAccess? owedAccess;
    private Guid selectedOwedInvoice;
    private string owedFilter = "";
    private int owedPage, owedStateFilter;
    private readonly SnapshotView<OwedInvoice[], (int Unpaid, decimal Total, int Ready)> owedTotals = new(static items =>
    {
        var unpaid = items.Where(i => !i.Paid && i.Total > 0).ToArray();
        return (unpaid.Length, unpaid.Sum(i => (decimal)i.Total), unpaid.Count(i => i.CanTravel));
    });
    private readonly SnapshotView<(OwedInvoice[] Items, string Search, int State), OwedInvoice[]> owedResults = new(static key =>
    {
        var term = key.Search.Trim();
        return key.Items.Where(i => (key.State == 3 || key.State == 0 && !i.Paid
                || key.State == 1 && i.CanTravel || key.State == 2 && i.Paid)
            && (term.Length == 0 || i.Id.ToString().Contains(term, StringComparison.OrdinalIgnoreCase)
                || i.Lines.Any(l => l.Name.Contains(term, StringComparison.OrdinalIgnoreCase)))).ToArray();
    });

    private void DrawOwedInvoices()
    {
        var service = plugin.OwedInvoices;
        var invitations = plugin.Store.Readers;
        if (invitations.Count == 0)
        {
            service.EnsureLoaded(null);
            TraderStyle.EmptyState("Invoices from your friends' stores", "Connect a friend invitation to view invoices for your completed deliveries.");
            if (TraderStyle.PrimaryButton("Connect a store")) OpenStorePeople(2);
            return;
        }
        if (owedAccess == null || !invitations.Contains(owedAccess))
        {
            owedAccess = invitations.FirstOrDefault(a => a.Url == plugin.Config.Ui.InvoiceStoreUrl) ?? invitations[0];
            selectedOwedInvoice = Guid.Empty; owedPage = 0;
        }
        TraderStyle.FieldLabel("Store");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##OwedStore", owedAccess.DisplayName))
        {
            foreach (var access in invitations)
                if (ImGui.Selectable(access.DisplayName + "##" + access.Url, access == owedAccess))
                {
                    owedAccess = access; selectedOwedInvoice = Guid.Empty; owedPage = 0;
                    plugin.Config.Ui.InvoiceStoreUrl = access.Url; plugin.Save();
                }
            ImGui.EndCombo();
        }
        service.EnsureLoaded(owedAccess);
        ImGui.BeginDisabled(service.Busy);
        if (TraderStyle.SecondaryButton(service.Busy ? "Refreshing…" : "Refresh invoices")) service.Refresh();
        ImGui.EndDisabled();
        TraderStyle.NextAction("Help"); StoreHelp("OwedHelp", "Your invoices", "The owner issues invoices for completed deliveries. Prices and quantities are itemized below. This page refreshes every 30 seconds while open. A ready mannequin is a created listing, not a payment receipt. Buy the item manually and ask the owner to mark the invoice paid.");
        if (service.Error.Length > 0) UiTone.Wrapped(UiTone.Warning, service.Error);
        if (service.Snapshot is not { } snapshot)
        {
            if (service.Busy) TraderStyle.Loading("Loading your invoices…");
            return;
        }
        if (service.UpdatedAt is { } at) ImGui.TextWrapped($"{snapshot.StoreName} · Updated {at.ToLocalTime():t}");
        if (!service.Fresh) UiTone.Wrapped(UiTone.Warning, "Showing the last loaded invoices. Refresh successfully before travelling.");
        var totals = owedTotals.Get(snapshot.Items);
        TraderStyle.Metrics("OwedTotals", UiIcon.Receipt, $"{totals.Unpaid:N0}", "Invoices owed",
            UiIcon.Store, $"{totals.Total:N0}", "Gil owed",
            UiIcon.Items, $"{totals.Ready:N0}", "Ready to pay");
        ImGui.Spacing();
        if (BeginStoreFilters("OwedFilters"))
        {
            if (TraderStyle.SearchField("##OwedFilter", "Find an invoice or item…", ref owedFilter)) owedPage = 0;
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1);
            if (ImGui.Combo("##OwedStatus", ref owedStateFilter, "Unpaid\0Ready to pay\0Paid\0All invoices\0")) owedPage = 0;
            TraderStyle.Tooltip("Filter invoice status"); ImGui.EndTable();
        }
        var invoices = owedResults.Get((snapshot.Items, owedFilter, owedStateFilter));
        if (invoices.Length == 0)
        {
            TraderStyle.EmptyState("No matching invoices", snapshot.Items.Length == 0
                ? "Invoices will appear here when this store's owner issues them for your completed deliveries."
                : "You have no invoices matching these filters. Select All invoices to see your history.");
            return;
        }
        TraderStyle.Pagination("OwedPages", invoices.Length, 12, ref owedPage);
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(620);
        if (ImGui.BeginTable("OwedList", wide ? 4 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, TraderStyle.ListHeight(selectedOwedInvoice == Guid.Empty ? 48 : 240, 140, 360))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Invoice", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn("Total · gil", ImGuiTableColumnFlags.WidthStretch, 1);
            if (wide) { ImGui.TableSetupColumn("Payment", ImGuiTableColumnFlags.WidthStretch, 1.6f); ImGui.TableSetupColumn("Issued", ImGuiTableColumnFlags.WidthStretch, 1.2f); }
            ImGui.TableHeadersRow();
            foreach (var invoice in invoices.Skip(owedPage * 12).Take(12))
            {
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                if (ImGui.Selectable(invoice.Id.ToString()[..8], selectedOwedInvoice == invoice.Id, ImGuiSelectableFlags.SpanAllColumns)) selectedOwedInvoice = invoice.Id;
                TraderStyle.Tooltip(invoice.Id.ToString());
                if (!wide) { ImGui.TextWrapped(invoice.PaymentStatus); ImGui.TextDisabled(invoice.CreatedAt.ToLocalTime().ToString("d")); }
                ImGui.TableNextColumn(); ImGui.TextColored(TraderStyle.Accent, $"{invoice.Total:N0}");
                if (wide)
                {
                    ImGui.TableNextColumn(); ImGui.TextColored(invoice.Paid || invoice.CanTravel ? TraderStyle.Success : TraderStyle.Muted, invoice.PaymentStatus);
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(invoice.CreatedAt.ToLocalTime().ToString("g"));
                }
            }
            ImGui.EndTable();
        }
        var chosen = invoices.FirstOrDefault(i => i.Id == selectedOwedInvoice);
        if (chosen == null) { ImGui.TextDisabled("Select an invoice for its items and payment destination."); return; }
        ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
        if (TraderStyle.SmallAction("Close invoice details")) selectedOwedInvoice = Guid.Empty;
        TraderStyle.Section($"Invoice {chosen.Id.ToString()[..8]}", $"{snapshot.StoreName} · {chosen.RequestIds.Length} completed deliveries · {chosen.CreatedAt.ToLocalTime():g}");
        DrawInvoiceLines(chosen.Lines, "OwedLines");
        ImGui.TextColored(TraderStyle.Accent, $"Total: {chosen.Total:N0} gil");
        if (TraderStyle.SecondaryButton("Copy invoice##owed"))
            ImGui.SetClipboardText($"{snapshot.StoreName}\nInvoice {chosen.Id}\n" + string.Join("\n", chosen.Lines.Select(l => $"{l.Name}{(l.HighQuality ? " HQ" : "")} × {l.Quantity:N0} @ {l.UnitPrice:N0} gil = {l.Amount:N0} gil")) + $"\nTotal: {chosen.Total:N0} gil\nStatus: {chosen.PaymentStatus}");
        ImGui.Spacing();
        TraderStyle.Section("Payment", chosen.PaymentStatus);
        if (chosen.Paid)
            ImGui.TextWrapped($"Recorded as paid by the store owner{(chosen.PaidAt is { } paidAt ? $" on {paidAt.ToLocalTime():g}" : "")}.");
        else if (chosen.Total == 0) ImGui.TextDisabled("This invoice requires no gil payment.");
        else if (chosen.Payment is { State: "created" } payment)
        {
            var address = PaymentAddress(payment);
            var item = payment.Item is { } gear
                ? $"{(string.IsNullOrWhiteSpace(gear.Name) ? PaymentItemName(gear.ItemId) : gear.Name)}{(gear.HighQuality ? " · HQ" : "")}" : "Ask the owner which item was listed (older listing).";
            ImGui.TextWrapped($"Buy one: {item} · {chosen.Total:N0} gil");
            ImGui.TextWrapped($"{payment.Seller}@{payment.World} · Retainer: {payment.Retainer}");
            ImGui.TextWrapped($"{payment.Mannequin} · {address}");
            ImGui.BeginDisabled(!chosen.CanTravel || !service.Fresh || service.Busy);
            if (TraderStyle.PrimaryButton("Travel to house"))
            {
                var access = owedAccess; var id = chosen.Id;
                plugin.QueueAction(() => service.Travel(access, id));
            }
            ImGui.EndDisabled();
            TraderStyle.Tooltip("Uses Lifestream to travel to the registered house plot on your current character. Enter the house and buy the item manually. Housing access and world/DC travel restrictions still apply.");
            if (TraderStyle.SecondaryButton("Copy payment details"))
                ImGui.SetClipboardText($"{snapshot.StoreName} · Invoice {chosen.Id}\n{payment.Mannequin}\n{address}\nSeller: {payment.Seller}@{payment.World}\nRetainer: {payment.Retainer}\nBuy one {item} for {chosen.Total:N0} gil");
            ImGui.TextWrapped($"Listing confirmed {payment.UpdatedAt.ToLocalTime():g}. Availability and payment are not monitored.");
        }
        else ImGui.TextWrapped(chosen.Payment?.State == "attention"
            ? "The store owner needs to check this payment listing. Your invoice remains available here."
            : "The payment destination will appear once the store creates and confirms its mannequin listing.");
        if (service.TravelStatus.Length > 0) ImGui.TextWrapped(service.TravelStatus);
        if (ImGui.CollapsingHeader("Included delivery IDs##owed")) foreach (var id in chosen.RequestIds) ImGui.TextUnformatted(id.ToString());
    }

    private static string PaymentItemName(uint itemId) =>
        Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId)?.Name.ExtractText() ?? $"Item {itemId}";

    private static string PaymentAddress(InvoicePayment payment)
    {
        if (!FuelHouseAddress.TryParse(payment.HouseAddress, out var a)) return "House address unavailable";
        var world = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRowOrDefault((uint)a.World)?.Name.ExtractText();
        return $"{(string.IsNullOrWhiteSpace(world) ? payment.World : world)} · {LifestreamClient.DistrictName(a.City)} · Ward {a.Ward}, Plot {a.Plot}";
    }
}
