using AsheTrader.Workflow;

namespace AsheTrader.Core.Tests.Jobs;

public class FriendSupplyProfileTests
{
    [Fact]
    public void HoldsPersistThroughPublishingAndDraftChangesStayIsolated()
    {
        var profile = Profile();
        profile.Items[0].HoldQuantity = 5000;
        profile.Items[1].HoldQuantity = ulong.MaxValue;
        var published = profile.ToTemplate([11, 22]);
        var restored = Newtonsoft.Json.JsonConvert.DeserializeObject<SavedTransferJob>(
            Newtonsoft.Json.JsonConvert.SerializeObject(published))!;
        Assert.Equal(5000UL, restored.Definition.SourceHoldQuantity);
        Assert.Equal(ulong.MaxValue, restored.AdditionalItems[0].SourceHoldQuantity);
        var draft = FriendSupplyProfile.FromLegacy(restored);
        Assert.True(draft.MatchesPublished(restored));
        Assert.Equal(ulong.MaxValue, draft.Items[1].HoldQuantity);
        draft.Items[0].HoldQuantity = 9000;
        Assert.False(draft.MatchesPublished(restored));
        draft.RestoreProviders(FriendSupplyProfile.FromLegacy(restored));
        Assert.Equal(9000UL, draft.Items[0].HoldQuantity);
        Assert.Equal(5000UL, restored.Definition.SourceHoldQuantity);
        Assert.Equal(5000UL, published.Definition.SourceHoldQuantity);
    }

    [Fact]
    public void ExistingSavedProfilesHaveZeroHoldAndQualityHoldsAreIndependent()
    {
        var legacy = Newtonsoft.Json.JsonConvert.DeserializeObject<FriendSupplyItem>("{\"ItemId\":10155}")!;
        Assert.Equal(0UL, legacy.HoldQuantity);
        var profile = Profile();
        profile.Items[0].HoldQuantity = 100;
        profile.Items.Add(new() { ItemId = 10155, HighQuality = true, HoldQuantity = 7 });
        var definitions = profile.ToTemplate([11, 22]).ItemDefinitions.ToArray();
        Assert.Equal(100UL, definitions.Single(d => d.ItemId == 10155 && !d.HighQuality).SourceHoldQuantity);
        Assert.Equal(7UL, definitions.Single(d => d.ItemId == 10155 && d.HighQuality).SourceHoldQuantity);
    }

    private static FriendSupplyProfile Profile() => new()
    {
        Providers = [11, 22], Items = [new() { ItemId = 10155 }, new() { ItemId = 5110, Providers = [22] }],
        Meeting = new() { TerritoryId = 129, AetheryteId = 8, WorldId = 54, X = 1, Y = 2, Z = 3 }
    };

    [Fact]
    public void RemovalPreviewDoesNotMutateAndExplicitEmptyOverrideNeverBroadens()
    {
        var profile = Profile();
        var impact = profile.PreviewProviderRemoval([22]);
        Assert.Equal(2, impact.Affected.Count);
        Assert.Equal(5110u, Assert.Single(impact.WithoutProviders).ItemId);
        Assert.Equal(new ulong[] { 11, 22 }, profile.Providers);
        profile.RemoveProviders([22, 22, 999]);
        Assert.Equal(new ulong[] { 11 }, profile.Providers);
        Assert.Null(profile.Items[0].Providers);
        Assert.Empty(profile.Items[1].Providers!);
        Assert.Throws<InvalidOperationException>(() => profile.ToTemplate([11, 22]));
    }

    [Fact]
    public void RestoringProvidersKeepsOtherEditsAndDoesNotShareMutableLists()
    {
        var baseline = Profile(); var profile = Profile();
        profile.RemoveProviders([22]); profile.Name = "Edited name"; profile.Meeting.X = 88;
        profile.Items.Add(new() { ItemId = 777, Providers = [11, 33] });
        profile.RestoreProviders(baseline);
        Assert.Equal("Edited name", profile.Name); Assert.Equal(88, profile.Meeting.X);
        Assert.Equal(3, profile.Items.Count);
        Assert.Equal(new ulong[] { 22 }, profile.Items[1].Providers);
        Assert.Equal(new ulong[] { 11 }, profile.Items[2].Providers);
        profile.Providers.Clear(); profile.Items[1].Providers!.Clear();
        Assert.Equal(2, baseline.Providers.Count); Assert.Single(baseline.Items[1].Providers!);
    }

    [Fact]
    public void PublishedStatusIgnoresSelectionOrderAndEquivalentProviderOverrides()
    {
        var profile=Profile();var published=profile.ToTemplate([11,22]);
        profile.Providers.Reverse();profile.Items.Reverse();
        profile.Items.Single(i=>i.ItemId==10155).Providers=[22,11];
        Assert.True(profile.MatchesPublished(published));
        Assert.True(FriendSupplyProfile.FromLegacy(published).MatchesPublished(published));
        profile.Providers.Add(33); // No item uses this provider because both have explicit selections.
        Assert.True(profile.MatchesPublished(published));
    }

    [Fact]
    public void PublishedStatusDetectsChangedProvidersQualityMeetingAndUnpublishedDraft()
    {
        Assert.False(Profile().MatchesPublished(null));
        var original=Profile().ToTemplate([11,22]);
        var changed=Profile();changed.Items[0].Providers=[11];Assert.False(changed.MatchesPublished(original));
        changed=Profile();changed.Items[0].HighQuality=true;Assert.False(changed.MatchesPublished(original));
        changed=Profile();changed.Meeting.X++;Assert.False(changed.MatchesPublished(original));
        changed=Profile();changed.Name="New stock";Assert.False(changed.MatchesPublished(original));
    }

    [Fact]
    public void IndependentSelectionCreatesSnapshotWithoutJobOrRecipient()
    {
        var profile = Profile();
        var template = profile.ToTemplate([11, 22]);
        Assert.Equal(new ulong[] { 11, 22 }, template.Definition.Sources);
        Assert.Equal(new ulong[] { 22 }, template.AdditionalItems[0].Sources);
        Assert.All(template.ItemDefinitions, d => Assert.Empty(d.Recipients));
        profile.Providers.Clear(); profile.Items[1].Providers!.Clear(); profile.Meeting.X = 99;
        Assert.Equal(2, template.Definition.Sources.Count);
        Assert.Single(template.AdditionalItems[0].Sources);
        Assert.Equal(1, template.Meeting.X);
        Assert.Equal(2, template.ItemDefinitions.Select(d => d.Id).Distinct().Count());
    }

    [Fact]
    public void LegacyMigrationPreservesDifferentItemProvidersQualityAndMeeting()
    {
        var legacy = new SavedTransferJob
        {
            Definition = new() { Name = "Supplies", ItemId = 10155, Sources = [11, 22], Recipients = [new() { CharacterId = 99 }] },
            AdditionalItems = [new() { ItemId = 5110, HighQuality = true, Sources = [22] }],
            Meeting = new() { TerritoryId = 129, AetheryteId = 8, WorldId = 54, X = 4 }
        };
        var draft = FriendSupplyProfile.FromLegacy(legacy);
        var template = draft.ToTemplate([11, 22]);
        Assert.Null(draft.Items[0].Providers);
        Assert.Equal(new ulong[] { 22 }, draft.Items[1].Providers);
        Assert.Equal("Supplies", template.Definition.Name);
        Assert.True(template.AdditionalItems[0].HighQuality);
        draft.Meeting.X = 8; draft.Providers.Clear();
        Assert.Equal(4, legacy.Meeting.X);
        Assert.Equal(2, legacy.Definition.Sources.Count);
    }

    [Fact]
    public void MissingProviderCannotSilentlyBroadenOrShrinkPublishedSelection()
    {
        var profile = Profile();
        Assert.Throws<InvalidOperationException>(() => profile.ToTemplate([11]));
        profile.Providers.Remove(22);
        Assert.Throws<InvalidOperationException>(() => profile.ToTemplate([11, 22]));
        profile.Items[1].Providers = [];
        Assert.Throws<InvalidOperationException>(() => profile.ToTemplate([11, 22]));
        profile.Items[1].Providers = null;
        Assert.Equal(new ulong[] { 11 }, profile.ToTemplate([11, 22]).AdditionalItems[0].Sources);
    }

    [Fact]
    public void DuplicateQualityRejectedButNormalAndHqCanBeOfferedSeparately()
    {
        var profile = Profile();
        profile.Items.Add(new() { ItemId = 10155 });
        Assert.Throws<InvalidOperationException>(() => profile.ToTemplate([11, 22]));
        profile.Items[^1].HighQuality = true;
        Assert.Equal(3, profile.ToTemplate([11, 22]).ItemDefinitions.Count());
    }

    [Fact]
    public void EmptySelectionOrMissingMeetingCannotBePublished()
    {
        Assert.Throws<InvalidOperationException>(() => new FriendSupplyProfile().ToTemplate([11, 22]));
        var profile = Profile();profile.Meeting.AetheryteId = 0;
        Assert.Throws<InvalidOperationException>(() => profile.ToTemplate([11, 22]));
        profile = Profile();profile.Items.Clear();
        Assert.Throws<InvalidOperationException>(() => profile.ToTemplate([11, 22]));
        profile = Profile();profile.Items = Enumerable.Range(2, 51).Select(i => new FriendSupplyItem { ItemId = (uint)i }).ToList();
        Assert.Throws<InvalidOperationException>(() => profile.ToTemplate([11, 22]));
    }
}
