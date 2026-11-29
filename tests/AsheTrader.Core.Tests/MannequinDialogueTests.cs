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
        => Assert.True(MannequinDialogue.CanAdvance(true, false, false, "Mannequin", speaker, []));

    [Theory]
    [InlineData(false, false, false, "Mannequin", "")]
    [InlineData(true, true, false, "Mannequin", "")]
    [InlineData(true, true, false, "Mannequin", "Mannequin")]
    [InlineData(true, false, true, "Mannequin", "Mannequin")]
    [InlineData(true, false, false, "", "")]
    [InlineData(true, false, false, "Mannequin", "Other NPC")]
    public void OtherTargetsCutscenesAndModalsCannotBeAdvanced(bool expected, bool cutscene, bool blocked, string target, string speaker)
        => Assert.False(MannequinDialogue.CanAdvance(expected, cutscene, blocked, target, speaker, []));

    [Theory]
    [InlineData("Vaenana", true)]
    [InlineData(" Vaenana ", true)]
    [InlineData("Other NPC", false)]
    [InlineData("Vaena", false)]
    public void RegistrationAcceptsOnlyKnownRetainerGreetings(string speaker, bool expected)
        => Assert.Equal(expected, MannequinDialogue.CanAdvance(true, false, false, "Mannequin", speaker, ["Vaenana", "Siirerina"]));

    [Fact]
    public void ListingRejectsAnotherOwnedRetainerWhenAssignmentIsKnown()
        => Assert.False(MannequinDialogue.CanAdvance(true, false, false, "Mannequin", "Siirerina", ["Vaenana"]));

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void KnownRetainerDoesNotBypassInteractionGuards(bool expectedTarget, bool cutscene, bool blocked)
        => Assert.False(MannequinDialogue.CanAdvance(expectedTarget, cutscene, blocked, "Mannequin", "Vaenana", ["Vaenana"]));
}
