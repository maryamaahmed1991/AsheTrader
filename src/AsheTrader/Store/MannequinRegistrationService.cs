using AsheTrader.Core.Store;

namespace AsheTrader.Store;

internal sealed partial class MannequinListingService
{
    private enum RegistrationStage { Open, Read, Close, Save }
    private sealed record Registration(ListingProfile Profile, StoreAccess Access, ulong Target, string[] Retainers, bool RestoreMulti)
    {
        public ListingProfile Verified { get; set; } = Profile;
        public RegistrationStage Stage { get; set; }
        public long Started { get; } = Environment.TickCount64;
        public long After { get; set; }
    }
    private Registration? registration;
    public bool Registering => registration != null;
    public bool CanRegister => healthy && !Busy && pending == null && journal.Task == null && Available && plugin.Store.Publisher != null;

    public void Register(string label, uint item, bool hq, ulong expectedCharacter, ulong expectedTarget, string? patterns = null)
    {
        try
        {
            if (!CanRegister) throw new InvalidOperationException("Finish active jobs and connect this PC as a store publisher before registering.");
            if (Plugin.PlayerState.ContentId != expectedCharacter || Plugin.TargetManager.Target?.GameObjectId != expectedTarget)
                throw new InvalidOperationException("The character or selected mannequin changed. Select it again and retry.");
            if (NativeMannequin.RegistrationMenuBlocked)
                throw new InvalidOperationException("Close the current game dialogue first. Select the mannequin without opening its menu, then register it.");
            var profile = NativeMannequin.CaptureTarget(plugin, label, item, hq, patterns);
            var retainers = plugin.AutoRetainer.GetOwnedRetainerNames(expectedCharacter);
            var ar = plugin.AutoRetainer.GetStatus();
            if (ar.Busy != false || ar.MultiModeEnabled == null)
                throw new InvalidOperationException("Wait for AutoRetainer's current action to finish before registering the mannequin.");
            if (ar.MultiModeEnabled == true && !plugin.AutoRetainer.TryDisableMultiMode(out var error))
                throw new InvalidOperationException(error);
            registration = new(profile, plugin.Store.Publisher!, expectedTarget, retainers, ar.MultiModeEnabled == true);
            Status = $"Checking mannequin access for {profile.CharacterName}@{profile.World}…";
            plugin.Record(Status);
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    public void CancelRegistration()
    {
        if (registration == null) return;
        // Saving is already in flight; its completion still reports the saved profile.
        registration = null;
        nextPoll = Environment.TickCount64 + 15000;
        Status = "Registration stopped. No payment listing was created. Close the mannequin menu before continuing.";
    }

    private void UpdateRegistration()
    {
        var r = registration!;
        var now = Environment.TickCount64;
        if (now - r.Started > 30000) throw new TimeoutException($"Mannequin registration timed out during {r.Stage}. Use Queue options & diagnostics → Copy mannequin diagnostics.");
        if (now < r.After) return;
        r.After = now + 250;
        if (plugin.Store.Publisher != r.Access) throw new InvalidOperationException("The store connection changed.");
        NativeMannequin.VerifyLocation(r.Profile);
        var mannequin = NativeMannequin.Find(r.Profile, requireTargetable: r.Stage == RegistrationStage.Open);
        var selected = Plugin.TargetManager.Target?.GameObjectId;
        if (mannequin?.GameObjectId != r.Target || (selected != r.Target && (r.Stage != RegistrationStage.Close || selected != null)))
            throw new InvalidOperationException("The selected mannequin changed.");
        // Before reading sale settings, any of this seller's retainers may give the greeting.
        // The actual assignment must still be verified from MerchantSetting below.
        if (r.Stage is RegistrationStage.Read or RegistrationStage.Close && NativeMannequin.HandleOpeningDialogue(mannequin!, r.Target,
            r.Stage == RegistrationStage.Read ? r.Retainers : [r.Verified.RetainerName], plugin.Record))
        {
            r.After = now + 750;
            Status = "Continuing the mannequin dialogue…";
            return;
        }
        if (r.Stage == RegistrationStage.Open)
        {
            NativeMannequin.Interact(mannequin!);
            r.Stage = RegistrationStage.Read;
            r.After = now + 500;
            Status = "Detecting the assigned retainer…";
        }
        else if (r.Stage == RegistrationStage.Read)
        {
            if (!NativeMannequin.SettingsOpen)
            {
                if (NativeMannequin.OpenSettings()) r.After = now + 750;
                return;
            }
            var retainer = NativeMannequin.ReadAssignedRetainer(r.Retainers);
            if (retainer == null) throw new InvalidOperationException("The assigned retainer could not be verified against this character's AutoRetainer roster. Log into its owner and register again.");
            r.Verified = r.Profile with { RetainerName = retainer };
            r.Stage = RegistrationStage.Close;
            Status = $"Verified {r.Verified.CharacterName} → {retainer}. Closing settings…";
            plugin.Record(Status);
        }
        else if (r.Stage == RegistrationStage.Close && NativeMannequin.CloseCompletedListing(r.Verified))
        {
            r.Stage = RegistrationStage.Save;
            Status = "Saving mannequin profile…";
            pending = Work(async () =>
            {
                var saved = await api.Send<ListingProfileSaveResult>(r.Access, HttpMethod.Put, "v1/billing/profiles", r.Verified, lifetime.Token);
                return () =>
                {
                    var restore = registration == r && r.RestoreMulti;
                    registration = null;
                    nextPoll = Environment.TickCount64 + 15000;
                    Status = $"{(saved.Updated ? "Updated existing registration" : "Registered mannequin")}: {r.Verified.Label}. Seller: {r.Verified.CharacterName}@{r.Verified.World} · Retainer: {r.Verified.RetainerName}.";
                    plugin.Record(Status);
                    plugin.Billing.Refresh();
                    if (restore) plugin.CompletionHandoff.Request("mannequin registration");
                };
            });
        }
    }
}
