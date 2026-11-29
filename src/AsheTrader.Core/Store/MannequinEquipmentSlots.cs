using System.Globalization;

namespace AsheTrader.Core.Store;

public enum MannequinEquipmentKind { MainHand, OffHand, Head, Body, Hands, Legs, Feet, Ears, Neck, Wrists, Ring }
public readonly record struct MannequinSlotBinding(uint Node, uint ClickParameter);
public readonly record struct MannequinSlotState(bool LayoutValid, bool Enabled, bool DetailsVisible, string Item, string Price, bool SoldOut);

public static class MannequinEquipmentSlots
{
    // MerchantSetting ULD nodes, checked against the live 0.8.1.6 diagnostic report.
    public static IReadOnlyList<MannequinSlotBinding> Bindings(MannequinEquipmentKind kind) => kind switch
    {
        MannequinEquipmentKind.MainHand => [new(39, 1)], MannequinEquipmentKind.OffHand => [new(45, 2)],
        MannequinEquipmentKind.Head => [new(40, 3)], MannequinEquipmentKind.Body => [new(41, 4)],
        MannequinEquipmentKind.Hands => [new(42, 5)], MannequinEquipmentKind.Legs => [new(43, 6)],
        MannequinEquipmentKind.Feet => [new(44, 7)], MannequinEquipmentKind.Ears => [new(46, 8)],
        MannequinEquipmentKind.Neck => [new(47, 9)], MannequinEquipmentKind.Wrists => [new(48, 10)],
        MannequinEquipmentKind.Ring => [new(49, 11), new(50, 12)], _ => [],
    };

    public static readonly MannequinSlotBinding[] Ordered = Enum.GetValues<MannequinEquipmentKind>().SelectMany(Bindings).ToArray();

    public static string[] ParsePatterns(string patterns)
    {
        if (patterns.Length > 200) throw new ArgumentException("Use up to 200 characters for payment item names.");
        var terms = patterns.Split([',', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (terms.Length is 0 or > 16) throw new ArgumentException("Enter 1–16 comma-separated item names or partial names.");
        return terms;
    }

    public static bool NameMatches(string name, IReadOnlyList<string> patterns) => patterns.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));

    public static bool IsEmpty(MannequinSlotState slot) => slot.LayoutValid && slot.Enabled && !slot.DetailsVisible
        && !slot.SoldOut && string.IsNullOrWhiteSpace(slot.Item) && string.IsNullOrWhiteSpace(slot.Price);

    public static bool Matches(MannequinSlotState slot, string expectedItem, long amount)
        => slot.LayoutValid && slot.DetailsVisible && !slot.SoldOut && amount > 0
            && string.Equals(slot.Item.Trim(), expectedItem.Trim(), StringComparison.OrdinalIgnoreCase)
            && TryPrice(slot.Price, out var price) && price == amount;

    private static bool TryPrice(string text, out long amount)
    {
        // Accept only digits, grouping separators and the game's gil glyph, never arbitrary text containing a number.
        var digits = new System.Text.StringBuilder();
        foreach (var c in text)
            if (c is >= '0' and <= '9') digits.Append(c);
            else if (!char.IsWhiteSpace(c) && c is not ',' and not '.' and not '\uE049') { amount = 0; return false; }
        return long.TryParse(digits.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out amount);
    }
}
