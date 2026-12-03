using System.Text.Json;
using AsheTrader.Core.Ui;

namespace AsheTrader.Core.Tests;

public sealed class WorkspacePreferencesTests
{
    [Fact]
    public void ReloadRestoresWorkspaceAndIndependentSubpages()
    {
        var original = new WorkspacePreferences { Page = 10, TransferPage = 10, ConnectionPage = 12, FuelPage = 3, ConnectionSection = 2, PreferencesView = 1, ManualView = 1, InvoiceView = 2, StorePage = 3, Accent = 2, HighContrast = true, DarkMode = true, TextSize = 2 };
        var restored = JsonSerializer.Deserialize<WorkspacePreferences>(JsonSerializer.Serialize(original))!;
        restored.Normalize();
        Assert.Equal(10, restored.Page);
        Assert.Equal(10, restored.TransferPage);
        Assert.Equal(12, restored.ConnectionPage);
        Assert.Equal(3, restored.FuelPage);
        Assert.Equal(2, restored.ConnectionSection);
        Assert.Equal(1, restored.PreferencesView);
        Assert.Equal(1, restored.ManualView);
        Assert.Equal(2, restored.InvoiceView);
        Assert.Equal(3, restored.StorePage);
        Assert.Equal(2, restored.Accent);
        Assert.True(restored.HighContrast);
        Assert.True(restored.DarkMode);
        Assert.Equal(2, restored.TextSize);
    }

    [Fact]
    public void OldConfigurationGetsValidDefaultsWithoutStartingWork()
    {
        var restored = JsonSerializer.Deserialize<WorkspacePreferences>("{}")!;
        restored.Normalize();
        Assert.Equal(1, restored.Page);
        Assert.False(restored.DarkMode);
        Assert.Equal(1, restored.TextSize);
        Assert.Equal(3, restored.Accent);
        Assert.Equal(-1, restored.StorePage); // First visit chooses the page appropriate for this PC's role.
        Assert.All(WorkspaceNavigation.TransferPages, page => Assert.Equal("Transfers", WorkspaceNavigation.Get(page).Area));
    }

    [Fact]
    public void UnknownPagesAndThemeValuesCannotBreakRendering()
    {
        var preferences = new WorkspacePreferences { Page = 500, TransferPage = 7, ConnectionPage = 4, FuelPage = -30, ConnectionSection = 90, PreferencesView = -2, ManualView = 90, InvoiceView = -4, StorePage = 30, Accent = 999, TextSize = 999 };
        preferences.Normalize();
        Assert.Equal(1, preferences.Page);
        Assert.Equal(1, preferences.TransferPage);
        Assert.Equal(0, preferences.ConnectionPage);
        Assert.Equal(0, preferences.FuelPage);
        Assert.Equal(3, preferences.ConnectionSection);
        Assert.Equal(0, preferences.PreferencesView);
        Assert.Equal(1, preferences.ManualView);
        Assert.Equal(0, preferences.InvoiceView);
        Assert.Equal(4, preferences.StorePage); // Invoices is the fifth store page.
        Assert.Equal(4, preferences.Accent);
        Assert.Equal(2, preferences.TextSize);
    }

    [Theory]
    [InlineData("  RETAINERS  ", 6)]
    [InlineData("past trades", 10)]
    [InlineData("profiles", 12)]
    [InlineData("manual", 11)]
    [InlineData("credits", 4)]
    public void NavigationSearchFindsWorkflowsByUserTerms(string term, int page)
        => Assert.Contains(WorkspaceNavigation.Routes.Where(route => WorkspaceNavigation.Matches(route, term)), route => route.Id == page);
}
