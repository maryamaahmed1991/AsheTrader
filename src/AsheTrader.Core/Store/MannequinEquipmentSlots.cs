using System.Globalization;

namespace AsheTrader.Core.Store;

public enum MannequinEquipmentKind { Head, Body, Hands, Legs, Feet, Ears, Neck, Wrists, Ring }
public readonly record struct MannequinSlotBinding(uint Node, uint ClickParameter);
public readonly record struct MannequinSlotState(bool LayoutValid, bool Enabled, bool DetailsVisible, string Item, string Price, bool SoldOut);

public static class MannequinEquipmentSlots
{
    // MerchantSetting ULD nodes, checked against the live 0.8.1.6 diagnostic report.
    public static IReadOnlyList<MannequinSlotBinding> Bindings(MannequinEquipmentKind kind) => kind switch
    {
        MannequinEquipmentKind.Head => [new(40, 3)], MannequinEquipmentKind.Body => [new(41, 4)],
        MannequinEquipmentKind.Hands => [new(42, 5)], MannequinEquipmentKind.Legs => [new(43, 6)],
        MannequinEquipmentKind.Feet => [new(44, 7)], MannequinEquipmentKind.Ears => [new(46, 8)],
        MannequinEquipmentKind.Neck => [new(47, 9)], MannequinEquipmentKind.Wrists => [new(48, 10)],
        MannequinEquipmentKind.Ring => [new(49, 11), new(50, 12)], _ => [],
    };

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
