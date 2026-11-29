using AsheTrader.Core.Store;
using AsheTrader.Store;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private string mannequinLabel = "Payment mannequin", mannequinItemSearch = "Copper Ring", mannequinFilter = "";
    private uint mannequinItem;
    private bool mannequinHq;
    private (uint Id, string Name)[]? paymentGear;
    private (uint Id, string Name)[] filteredPaymentGear = [];
    private string? lastPaymentSearch;
    private bool addingMannequin;
    private int mannequinPage;
    private string? mannequinDiagnosticsToCopy;
    private string mannequinCopyNotice = "";
    private int mannequinCopyPending;
    private readonly Dictionary<Guid, Guid> invoiceProfiles = [];

    private void DrawMannequinSetup()
    {
        var service = plugin.Listings;
        if (!ImGui.CollapsingHeader("Payment mannequins###MannequinSetup", ImGuiTreeNodeFlags.DefaultOpen)) return;
        ImGui.PushID("PaymentMannequins");
        TraderStyle.Section("Choose who makes your payment listings");
        if (TraderStyle.SecondaryButton(addingMannequin ? "Hide registration" : "Add mannequin")) addingMannequin = !addingMannequin;
        ImGui.SameLine();
        if (ImGui.SmallButton("i")) ImGui.OpenPopup("RegistrationHelp");
        if (ImGui.BeginPopup("RegistrationHelp"))
        {
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 30);
            ImGui.TextUnformatted("Log into the character who owns the mannequin's assigned retainer. Stand beside the mannequin in its FC house, select it, and register. We'll open the sale settings briefly to identify the retainer and verify this seller's access. No equipment is listed during registration.");
            ImGui.Spacing();
            ImGui.TextUnformatted("The seller, house and PC are saved with the profile. You can choose that profile from either trusted PC. Keep a tradable copy of the payment item in the seller's inventory or Armoury Chest for each listing.");
            ImGui.PopTextWrapPos(); ImGui.EndPopup();
        }
        if (addingMannequin) DrawMannequinRegistration();
        if (service.Registering)
        {
            TraderStyle.Badge("REGISTERING", TraderStyle.Information);
            if (ImGui.SmallButton("Stop registration")) plugin.QueueAction(service.CancelRegistration);
        }
        ImGui.TextWrapped(service.Status);
        DrawRegisteredMannequins();
        if (ImGui.CollapsingHeader("Queue options & diagnostics"))
        {
            TraderStyle.Badge(service.Paused ? "QUEUE PAUSED · THIS PC" : "QUEUE ENABLED · THIS PC", service.Paused ? TraderStyle.Gold : TraderStyle.Success);
            if (service.Paused && ImGui.Button("Allow queued mannequin listings on this PC")) service.ResumeQueue();
            if (!service.Paused && ImGui.Button("Pause mannequin queue")) service.Stop();
            ImGui.BeginDisabled(service.Busy);
            var enableAr = service.EnableAutoRetainerAfter;
            if (TraderStyle.Toggle("Enable AR Multi after a listing completes", ref enableAr)) service.EnableAutoRetainerAfter = enableAr;
            ImGui.EndDisabled();
            ImGui.BeginDisabled(Volatile.Read(ref mannequinCopyPending) != 0);
            if (ImGui.Button("Copy mannequin diagnostics"))
            {
                Interlocked.Exchange(ref mannequinCopyPending, 1);
                mannequinCopyNotice = "Capturing diagnostics on this PC…";
                plugin.QueueAction(() =>
                {
                    try { service.CaptureDiagnostics(); Interlocked.Exchange(ref mannequinDiagnosticsToCopy, service.Diagnostics); }
                    catch (Exception ex) { Interlocked.Exchange(ref mannequinDiagnosticsToCopy, $"Mannequin diagnostic capture failed at {DateTimeOffset.UtcNow:O}: {ex.Message}"); }
                    finally { Interlocked.Exchange(ref mannequinCopyPending, 0); }
                });
            }
            ImGui.EndDisabled();
            if (mannequinCopyNotice.Length > 0) ImGui.TextWrapped(mannequinCopyNotice);
            ImGui.TextDisabled("Capture on the PC running the listing. Reports are not shared between PCs.");
        }
        ImGui.PopID(); ImGui.Spacing(); ImGui.Separator();
    }

    private void DrawMannequinRegistration()
    {
        var service = plugin.Listings;
        var characterId = Plugin.PlayerState.ContentId;
        var character = plugin.Config.Characters.FirstOrDefault(c => c.ContentId == characterId);
        var target = Plugin.TargetManager.Target;
        var targetIsMannequin = target != null && NativeMannequin.IsMannequin(target);
        ImGui.Spacing();
        TraderStyle.Section("Listing character", character == null ? "Log into the seller and refresh characters under Connections." : $"{character.Name}@{character.World} · this PC");
        ImGui.TextWrapped("To use another seller, log into them before registering.");
        TraderStyle.Section("Selected mannequin", targetIsMannequin ? target!.Name.TextValue : "Select a mannequin in the game.");
        ImGui.BeginDisabled(!service.CanRegister);
        ImGui.SetNextItemWidth(-1); ImGui.InputTextWithHint("##MannequinLabel", "Profile name", ref mannequinLabel, 80);
        paymentGear ??= Plugin.DataManager.GetExcelSheet<Item>().Where(i => i.RowId > 1 && NativeMannequin.SupportedPaymentItem(i) && !i.Name.IsEmpty).Select(i => (i.RowId, i.Name.ToString())).OrderBy(i => i.Item2).ToArray();
        var selected = paymentGear.FirstOrDefault(i => i.Id == mannequinItem);
        ImGui.TextUnformatted("Payment equipment");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##PaymentItem", selected.Id == 0 ? "Choose equipment…" : selected.Name))
        {
            TraderStyle.SearchField("##PaymentGearSearch", "Search equipment…", ref mannequinItemSearch);
            if (lastPaymentSearch != mannequinItemSearch)
            {
                lastPaymentSearch = mannequinItemSearch;
                filteredPaymentGear = paymentGear.Where(i => i.Name.Contains(mannequinItemSearch.Trim(), StringComparison.OrdinalIgnoreCase)).Take(100).ToArray();
            }
            if (filteredPaymentGear.Length == 0) ImGui.TextDisabled("No matching equipment.");
            foreach (var item in filteredPaymentGear)
                if (ImGui.Selectable(item.Name + "##" + item.Id, item.Id == mannequinItem)) { mannequinItem = item.Id; mannequinHq = false; }
            ImGui.EndCombo();
        }
        if (mannequinItem != 0 && Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(mannequinItem)?.CanBeHq == true)
            ImGui.Checkbox("Use HQ equipment", ref mannequinHq);
        ImGui.BeginDisabled(character == null || !targetIsMannequin || mannequinItem == 0 || string.IsNullOrWhiteSpace(mannequinLabel));
        if (TraderStyle.PrimaryButton("Register selected mannequin"))
        {
            var label = mannequinLabel.Trim(); var item = mannequinItem; var hq = mannequinHq; var targetId = target!.GameObjectId;
            plugin.QueueAction(() => service.Register(label, item, hq, characterId, targetId));
        }
        ImGui.EndDisabled(); ImGui.EndDisabled();
        if (plugin.Store.Publisher == null) ImGui.TextWrapped("Connect this PC as a store publisher to register a mannequin.");
        else if (!service.CanRegister && !service.Registering) ImGui.TextWrapped("Finish active jobs before registering a mannequin.");
        ImGui.Spacing();
    }

    private void DrawRegisteredMannequins()
    {
        var profiles = plugin.Billing.Profiles;
        if (profiles.Length == 0)
        {
            TraderStyle.EmptyState("No payment mannequins", "Add a mannequin once, then select it when issuing an invoice.");
            return;
        }
        TraderStyle.SearchField("##MannequinFilter", "Find a seller, mannequin or retainer…", ref mannequinFilter);
        var matches = profiles.Where(p => string.IsNullOrWhiteSpace(mannequinFilter) || $"{p.Label} {p.CharacterName} {p.World} {p.RetainerName}".Contains(mannequinFilter.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        TraderStyle.Pagination("MannequinPages", matches.Length, 12, ref mannequinPage);
        if (matches.Length == 0) ImGui.TextDisabled("No matching mannequins.");
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(660);
        if (!ImGui.BeginTable("RegisteredMannequins", wide ? 3 : 1, TraderStyle.DataTable)) return;
        ImGui.TableSetupColumn("Seller & mannequin");
        if (wide) { ImGui.TableSetupColumn("Assigned retainer"); ImGui.TableSetupColumn("Payment equipment"); }
        ImGui.TableHeadersRow();
        foreach (var p in matches.Skip(mannequinPage * 12).Take(12))
        {
            ImGui.TableNextRow(); ImGui.TableNextColumn();
            ImGui.PushStyleColor(ImGuiCol.Text, TraderStyle.Accent);
            ImGui.TextWrapped(p.CharacterName + "@" + p.World);
            ImGui.PopStyleColor();
            ImGui.TextWrapped(p.Label);
            ImGui.TextDisabled(p.PeerId == plugin.Config.Workflow.PeerId ? "Runs on this PC" : "Runs on another publisher PC");
            if (wide) ImGui.TableNextColumn();
            ImGui.TextWrapped(wide ? p.RetainerName : "Retainer: " + p.RetainerName);
            if (wide) ImGui.TableNextColumn();
            var name = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(p.ItemId)?.Name.ToString() ?? p.ItemId.ToString();
            ItemIcons.Draw(p.ItemId, p.HighQuality);
            ImGui.TextWrapped(name + (p.HighQuality ? " · HQ" : " · NQ"));
        }
        ImGui.EndTable();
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
