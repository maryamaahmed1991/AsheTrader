using AsheTrader.Core.Store;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel(Plugin plugin)
{
    private string code = "", accessLabel = "", notice = "";
    private List<(uint Id, string Name)>? catalog;
    private string? revoke;
    private StoreAccess? parsed;
}
