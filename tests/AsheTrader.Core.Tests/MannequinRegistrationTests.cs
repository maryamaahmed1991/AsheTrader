using AsheTrader.Core.Store;

namespace AsheTrader.Core.Tests;

public sealed class MannequinRegistrationTests
{
    [Fact]
    public void SettingsMustIdentifyAnOwnedRetainerExactly()
    {
        Assert.Equal("Siirerina", MannequinRegistration.AssignedRetainer(["Head", "Siirerina", "Copper Ring"], ["Another", "Siirerina"]));
        Assert.Null(MannequinRegistration.AssignedRetainer(["SomeoneElse"], ["Siirerina"]));
        Assert.Null(MannequinRegistration.AssignedRetainer(["Siirerina's wares"], ["Siirerina"]));
    }

    [Fact]
    public void AmbiguousAndUnloadedMenusCannotAuthorizeSeller()
    {
        Assert.Null(MannequinRegistration.AssignedRetainer(["One", "Two"], ["One", "Two"]));
        Assert.Null(MannequinRegistration.AssignedRetainer([], ["One"]));
        Assert.Null(MannequinRegistration.AssignedRetainer(["One"], []));
    }

    [Fact]
    public void DuplicateLabelsAndPaddingDoNotCreateAmbiguity()
    {
        Assert.Equal("One", MannequinRegistration.AssignedRetainer([" One ", "One", ""], ["One", " One ", ""]));
        Assert.Null(MannequinRegistration.AssignedRetainer([""], [" "]));
    }
}
