using AsheTrader.Core.Store;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel(Plugin plugin)
{
    private string code = "", accessLabel = "", notice = "";
    private readonly TradeItemPicker stockPicker = new();
    private StoreAccess? parsed;
}
