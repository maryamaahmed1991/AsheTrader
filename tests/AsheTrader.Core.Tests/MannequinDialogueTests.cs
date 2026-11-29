using AsheTrader.Core.Store;

namespace AsheTrader.Core.Tests;

public sealed class MannequinDialogueTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Mannequin")]
    [InlineData(" Mannequin ")]
    public void OwnedInteractionAcceptsNarratorOrMannequinGreeting(string? speaker)
        => Assert.True(MannequinDialogue.CanAdvance(true, false, false, "Mannequin", speaker));

    [Theory]
    [InlineData(false, false, false, "Mannequin", "")]
    [InlineData(true, true, false, "Mannequin", "")]
    [InlineData(true, true, false, "Mannequin", "Mannequin")]
    [InlineData(true, false, true, "Mannequin", "Mannequin")]
    [InlineData(true, false, false, "", "")]
    [InlineData(true, false, false, "Mannequin", "Other NPC")]
    public void OtherTargetsCutscenesAndModalsCannotBeAdvanced(bool expected, bool cutscene, bool blocked, string target, string speaker)
        => Assert.False(MannequinDialogue.CanAdvance(expected, cutscene, blocked, target, speaker));
}
