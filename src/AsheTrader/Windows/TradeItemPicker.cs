using Lumina.Excel.Sheets;

namespace AsheTrader.Windows;

/// <summary>One localized catalogue per plugin load. Each picker keeps just its last bounded result.</summary>
internal sealed class TradeItemPicker
{
    internal readonly record struct Option(uint Id, string Name, bool CanBeHq, bool Tradable = true);
    private static Option[]? byId, byName;
    private static readonly Dictionary<uint, Option> known = [];
    private (string Query, int Limit, bool HqOnly, bool Store)? previous;
    private Option[] matches = [];

    // Opening an editor or showing a few saved items should not read the entire item sheet.
    internal static Option Lookup(uint id)
    {
        if (known.TryGetValue(id, out var option)) return option;
        if (Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(id) is not { } item || item.Name.IsEmpty)
            return default;
        return known[id] = new(id, item.Name.ToString(), item.CanBeHq, !item.IsUntradable);
    }

    internal Option[] Search(string query, int limit, bool hqOnly = false, bool store = false)
    {
        var key = (query, limit, hqOnly, store);
        if (previous == key) return matches;
        byId ??= Plugin.DataManager.GetExcelSheet<Item>().Where(i => i.RowId > 1 && !i.IsUntradable && !i.Name.IsEmpty)
            .Select(i => new Option(i.RowId, i.Name.ToString(), i.CanBeHq)).ToArray();
        var source = store ? byName ??= byId.OrderBy(i => i.Name).ToArray() : byId;
        matches = source.Where(i => (store || i.Id > 19) && (!hqOnly || i.CanBeHq)
            && i.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(limit).ToArray();
        previous = key;
        return matches;
    }
}
