using AsheTrader.Core.Ui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    internal void OpenTimelineEntry(ActivityEntry entry)
    {
        storePageInitialized = true;
        Guid.TryParse(entry.Target, out var id);
        if (entry.Source == "Requests")
        {
            selectedOrder = id; orderFilter = ""; orderStateFilter = 0; orderPage = 0;
            incomingHistory = plugin.Friends.IncomingOrders.Concat(plugin.Billing.Activity).Any(o => o.Id == id);
            OpenStorePage(StorePage.Activity);
        }
        else
        {
            plugin.Config.Ui.InvoiceSide = entry.Source == "Owed invoices" ? 1 : 0;
            if (entry.Source == "Owed invoices")
            {
                owedAccess = plugin.Store.Readers.FirstOrDefault(a => a.Url == (entry.StoreUrl.Length > 0 ? entry.StoreUrl : plugin.Config.Ui.InvoiceStoreUrl));
                plugin.Config.Ui.InvoiceStoreUrl = owedAccess?.Url ?? entry.StoreUrl;
                plugin.OwedInvoices.EnsureLoaded(owedAccess);
                selectedOwedInvoice = id; owedFilter = ""; owedStateFilter = 3; owedPage = 0;
            }
            else
            {
                selectedInvoice = id; invoiceFilter = ""; invoiceStateFilter = 0; invoicePage = 0;
                invoiceView = 0; invoiceViewInitialized = true; plugin.Config.Ui.InvoiceView = 0;
            }
            OpenStorePage(StorePage.Invoices);
        }
    }
}

internal sealed partial class FuelPanel
{
    internal void OpenTimeline() => page = plugin.Config.Ui.FuelPage;
}
