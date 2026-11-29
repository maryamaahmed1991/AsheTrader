using AsheTrader.Core.Store;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private string mannequinLabel = "Payment mannequin", mannequinRetainer = "", mannequinItemSearch = "Copper Ring";
    private uint mannequinItem;
    private bool mannequinHq;
    private (uint Id, string Name)[]? paymentGear;
    private readonly Dictionary<Guid, Guid> invoiceProfiles = [];

    private void DrawMannequinSetup()
    {
        var service = plugin.Listings;
        if (!ImGui.CollapsingHeader("Mannequin profiles · setup###MannequinSetup")) return;
        ImGui.TextWrapped("Register an existing assigned mannequin on its character's PC. Its profile is shared with the store owner and your trusted publisher PCs. The payment item must be carried by that character when the listing runs.");
        ImGui.TextWrapped(service.Status);
        ImGui.BeginDisabled(service.Busy);
        var enableAr = service.EnableAutoRetainerAfter;
        if (ImGui.Checkbox("Enable AR Multi on this PC after a listing completes", ref enableAr)) service.EnableAutoRetainerAfter = enableAr;
        ImGui.EndDisabled();
        if (service.Paused && ImGui.Button("Allow queued mannequin listings on this PC")) service.ResumeQueue();
        if (!service.Paused && ImGui.Button("Pause mannequin queue")) service.Stop();
        if (ImGui.Button("Copy mannequin diagnostics")) plugin.QueueAction(() => { service.CaptureDiagnostics(); ImGui.SetClipboardText(service.Diagnostics); });
        ImGui.BeginDisabled(plugin.Store.Publisher == null || service.Busy);
        ImGui.SetNextItemWidth(-1); ImGui.InputText("Profile name", ref mannequinLabel, 80);
        ImGui.SetNextItemWidth(-1); ImGui.InputText("Assigned retainer", ref mannequinRetainer, 40);
        TraderStyle.SearchField("##PaymentGearSearch", "Find payment equipment…", ref mannequinItemSearch);
        paymentGear ??= Plugin.DataManager.GetExcelSheet<Item>().Where(i => i.RowId > 1 && !i.IsUntradable && i.EquipSlotCategory.RowId != 0 && !i.Name.IsEmpty).Select(i => (i.RowId, i.Name.ToString())).OrderBy(i => i.Item2).ToArray();
        var selected = paymentGear.FirstOrDefault(i => i.Id == mannequinItem);
        if (ImGui.BeginCombo("Payment item", selected.Id == 0 ? "Select equipment" : selected.Name))
        {
            foreach (var item in paymentGear.Where(i => i.Name.Contains(mannequinItemSearch.Trim(), StringComparison.OrdinalIgnoreCase)).Take(100))
                if (ImGui.Selectable(item.Name + "##" + item.Id, item.Id == mannequinItem)) { mannequinItem = item.Id; mannequinHq = false; }
            ImGui.EndCombo();
        }
        ImGui.BeginDisabled(mannequinItem == 0 || Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(mannequinItem)?.CanBeHq != true);
        ImGui.Checkbox("HQ payment item", ref mannequinHq); ImGui.EndDisabled();
        ImGui.TextWrapped("On this character, target the mannequin and open ‘Select gear to sell’. Enter the assigned retainer's exact name, then record it. Existing assignments and existing listings are preserved.");
        ImGui.BeginDisabled(mannequinItem == 0 || string.IsNullOrWhiteSpace(mannequinLabel) || string.IsNullOrWhiteSpace(mannequinRetainer));
        if (TraderStyle.PrimaryButton("Record targeted mannequin"))
        { var name = mannequinLabel; var retainer = mannequinRetainer; var item = mannequinItem; var hq = mannequinHq; plugin.QueueAction(() => service.Capture(name, retainer, item, hq)); }
        ImGui.EndDisabled(); ImGui.EndDisabled();
        foreach (var profile in plugin.Billing.Profiles)
            ImGui.TextWrapped($"{profile.Label} · {profile.CharacterName}@{profile.World} · {profile.RetainerName} · {Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(profile.ItemId)?.Name.ToString() ?? profile.ItemId.ToString()}{(profile.HighQuality ? " HQ" : "")}");
    }
    private void DrawInvoiceListing(StoreInvoice invoice)
    {
        var billing = plugin.Billing;
        var listing = billing.Listings.Where(l => l.InvoiceId == invoice.Id && l.State != "cancelled").OrderByDescending(l => l.CreatedAt).FirstOrDefault();
        if (listing != null)
        {
            ImGui.TextWrapped($"Mannequin: {listing.State.ToUpperInvariant()} · {listing.Profile.CharacterName}@{listing.Profile.World} · {listing.Detail}");
            if (listing.State is "queued" or "attention" && TraderStyle.ConfirmButton("CancelListing", "Cancel listing task", "Cancel this listing task?", "If it needs attention, first inspect the mannequin and confirm no payment listing was created. Cancelling lets you submit a new task; it does not remove an in-game listing.", "I checked · cancel task")) billing.CancelListing(listing);
            return;
        }
        if (invoice.Paid || invoice.Total == 0) return;
        if (invoice.Total > InvoicePricing.MaximumUnitPrice) { ImGui.TextWrapped("This invoice exceeds the game's single-listing price limit. Use separate invoices for smaller groups of requests."); return; }
        if (billing.Profiles.Length == 0) { ImGui.TextDisabled("Record a mannequin profile above to create a payment listing."); return; }
        var selectedId = invoiceProfiles.GetValueOrDefault(invoice.Id);
        var profile = billing.Profiles.FirstOrDefault(p => p.Id == selectedId);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("Listing character & mannequin", profile == null ? "Choose a registered character on either PC" : $"{profile.CharacterName}@{profile.World} · {profile.Label}"))
        {
            foreach (var choice in billing.Profiles.OrderBy(p => p.World).ThenBy(p => p.CharacterName))
                if (ImGui.Selectable($"{choice.CharacterName}@{choice.World} · {choice.Label} · {choice.RetainerName}##{choice.Id}", choice.Id == selectedId)) invoiceProfiles[invoice.Id] = choice.Id;
            ImGui.EndCombo();
        }
        ImGui.BeginDisabled(profile == null);
        if (TraderStyle.ConfirmButton("CreateListing", "Create mannequin listing…", "Create this payment listing?",
            $"List one configured equipment item for {invoice.Total:N0} gil. The selected PC will pause AR Multi, log in the mannequin character and travel to its house. This does not mark the invoice paid.", "Queue listing") && profile != null) billing.QueueListing(invoice, profile);
        ImGui.EndDisabled();
    }
}
