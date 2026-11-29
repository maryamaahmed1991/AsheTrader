using AsheTrader.Core.Store;

namespace AsheTrader.Core.Tests;

public sealed class MannequinEquipmentSlotsTests
{
    private static MannequinSlotState Empty => new(true, true, false, "", "", false);

    [Fact]
    public void PartialNamesMatchAnyTermWithoutMatchingUnrelatedGear()
    {
        var terms = MannequinEquipmentSlots.ParsePatterns(" Copper, brass ring\nCOPPER, ");
        Assert.Equal(new[] { "Copper", "brass ring" }, terms);
        Assert.True(MannequinEquipmentSlots.NameMatches("Copper Gorget", terms));
        Assert.True(MannequinEquipmentSlots.NameMatches("Brass Ring", terms));
        Assert.False(MannequinEquipmentSlots.NameMatches("Brass Earrings", terms));
        Assert.False(MannequinEquipmentSlots.NameMatches("Iron Sword", terms));
    }

    [Fact]
    public void SlotOrderStartsWithWeaponsAndEndsWithTwoDistinctRings()
    {
        Assert.Equal(Enumerable.Range(1, 12).Select(i => (uint)i), MannequinEquipmentSlots.Ordered.Select(s => s.ClickParameter));
        Assert.Equal(12, MannequinEquipmentSlots.Ordered.Select(s => s.Node).Distinct().Count());
    }

    [Fact]
    public void RejectsEmptyUnboundedAndTooManyPatterns()
    {
        Assert.Throws<ArgumentException>(() => MannequinEquipmentSlots.ParsePatterns(" , \n"));
        Assert.Throws<ArgumentException>(() => MannequinEquipmentSlots.ParsePatterns(new string('a', 201)));
        Assert.Throws<ArgumentException>(() => MannequinEquipmentSlots.ParsePatterns(string.Join(",", Enumerable.Range(1, 17))));
    }

    [Fact]
    public void LiveRingControlsMatchBothObservedButtons()
        => Assert.Equal(new[] { new MannequinSlotBinding(49, 11), new MannequinSlotBinding(50, 12) }, MannequinEquipmentSlots.Bindings(MannequinEquipmentKind.Ring));

    [Theory]
    [InlineData(false, true, false, "", "", false)]
    [InlineData(true, false, false, "", "", false)]
    [InlineData(true, true, true, "", "", false)]
    [InlineData(true, true, false, "Copper Ring", "", false)]
    [InlineData(true, true, false, "", "100", false)]
    [InlineData(true, true, false, "", "", true)]
    public void UnknownOccupiedAndDisabledSlotsAreNotEmpty(bool valid, bool enabled, bool visible, string item, string price, bool sold)
        => Assert.False(MannequinEquipmentSlots.IsEmpty(new(valid, enabled, visible, item, price, sold)));

    [Fact]
    public void CanChooseSecondRingWithoutReplacingFirst()
    {
        var slots = new[] { Empty with { DetailsVisible = true, Item = "Existing ring", Price = "99" }, Empty };
        Assert.Equal(1, Array.FindIndex(slots, MannequinEquipmentSlots.IsEmpty));
    }

    [Theory]
    [InlineData("8,402,800", true)]
    [InlineData("8.402.800", true)]
    [InlineData("8 402 800\uE049", true)]
    [InlineData("8402800", true)]
    [InlineData("8402801", false)]
    [InlineData("SOLD OUT 8402800", false)]
    [InlineData("-8402800", false)]
    [InlineData("", false)]
    public void VerifyExactAmountWithGameSeparators(string text, bool expected)
        => Assert.Equal(expected, MannequinEquipmentSlots.Matches(new(true, true, true, "Copper Ring", text, false), "Copper Ring", 8402800));

    [Fact]
    public void HiddenSoldOrWrongQualityCannotVerifyListing()
    {
        var slot = new MannequinSlotState(true, true, true, "Copper Ring", "8402800", false);
        Assert.False(MannequinEquipmentSlots.Matches(slot with { DetailsVisible = false }, "Copper Ring", 8402800));
        Assert.False(MannequinEquipmentSlots.Matches(slot with { SoldOut = true }, "Copper Ring", 8402800));
        Assert.False(MannequinEquipmentSlots.Matches(slot, "Copper Ring ", 8402800));
        Assert.False(MannequinEquipmentSlots.Matches(slot with { LayoutValid = false }, "Copper Ring", 8402800));
    }
}
