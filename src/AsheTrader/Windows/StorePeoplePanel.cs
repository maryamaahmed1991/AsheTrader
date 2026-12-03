using System.Numerics;
using AsheTrader.Core.Store;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private static readonly string[] PeopleViews = ["Friends", "Supplying clients", "Store connections"];
    private static readonly string[] AdminPeopleViews = ["Friends", "Supplying clients", "Store connections", "Hosting"];
    private bool peopleLoaded, invitePc, openInvite;
    private string newStoreName = "", peopleSearch = "", clientSearch = "", selectedFriend = "";
    private int friendFilter;
    private StoreManagement? peopleManagement;
    private FriendGrant[]? peopleGrants;
    private StoreKey[] peopleFriends = [], peopleClients = [], matchingFriends = [];
    private string cachedPeopleSearch = "";
    private int cachedFriendFilter = -1;
    private StoreAccess? peopleOwner;
    private readonly Dictionary<string, int> peopleAccessStates = [];

    private void OpenStorePeople(int view)
    { plugin.Config.Ui.StorePeopleView = view; plugin.Save(); OpenStorePage(StorePage.People); }

    private void RefreshPeople()
    {
        if (plugin.Store.Owner == null) return;
        peopleLoaded = true;
        if (!plugin.Store.Busy) plugin.QueueAction(plugin.Store.RefreshManagement);
        if (!plugin.Friends.Busy) plugin.QueueAction(plugin.Friends.RefreshGrants);
    }
    private void DrawPeople()
    {
        var service = plugin.Store;
        if (peopleOwner != service.Owner)
        {
            peopleOwner = service.Owner; peopleLoaded = false; selectedFriend = "";
            peopleManagement = null; peopleGrants = null;
        }
        if (service.Owner == null) { DrawStoreConnections(); return; }
        if (!peopleLoaded && !service.Busy && !plugin.Friends.Busy) RefreshPeople();
        var view = Math.Clamp(plugin.Config.Ui.StorePeopleView, 0, service.Management?.HostingAdmin == true ? 3 : 2);
        if (TraderStyle.Tabs("PeopleViews", service.Management?.HostingAdmin == true ? AdminPeopleViews : PeopleViews, ref view))
        { plugin.Config.Ui.StorePeopleView = view; plugin.Save(); }
        if (view == 2) { DrawStoreConnections(); return; }
        if (view == 3) { DrawHosting(true); return; }
        var friends = view == 0;
        ImGui.BeginDisabled(service.Busy || plugin.Friends.Busy);
        ImGui.BeginDisabled(service.GeneratedCode.Length > 0 && service.GeneratedRole is "reader" or "publisher");
        if (TraderStyle.PrimaryButton(friends ? "Invite friend" : "Add supplying client"))
        { invitePc = !friends; accessLabel = ""; openInvite = true; }
        ImGui.EndDisabled();
        TraderStyle.Tooltip("Copy or dismiss any pending code before creating another invitation.");
        TraderStyle.NextAction("Refresh"); if (TraderStyle.ActionButton("Refresh##People")) RefreshPeople();
        ImGui.EndDisabled(); TraderStyle.NextAction("Help");
        StoreHelp("PeopleHelp", friends ? "Friends and permissions" : "Clients and characters", friends
            ? "Invite a friend, copy their code, then choose what they may see from each supplying client. View only shares counts. Can request also permits automatic delivery. New friends start with no item access. Removing a friend revokes their invitation."
            : "A supplying client is one FFXIV instance with its own configuration, on this PC or another PC. Add a separate setup code for each. Choose its provider characters and items in My stock on that client. Store access is separate from trusted pairing in Connections.");
        if (service.Busy || plugin.Friends.Busy) ImGui.TextDisabled("Updating people and access…");
        if (service.GeneratedCode.Length > 0 && service.GeneratedRole is "reader" or "publisher")
        {
            ImGui.TextColored(TraderStyle.Success, $"Code ready · {service.GeneratedLabel}");
            TraderStyle.NextAction("Show code actions"); if (TraderStyle.SmallAction("Show code actions")) openInvite = true;
        }
        DrawInvitationDialog();
        if (service.Management is not { } management)
        {
            TraderStyle.EmptyState(service.Busy ? "Loading your store…" : "Store details unavailable", "Use Refresh to load friends and supplying clients.");
            return;
        }
        RebuildPeople(management);
        if (friends) DrawFriendsWorkspace(management); else DrawSupplyingClients(management);
        DrawAccessEditor();
    }
    private void RebuildPeople(StoreManagement management)
    {
        if (ReferenceEquals(peopleManagement, management) && ReferenceEquals(peopleGrants, plugin.Friends.Grants)
            && cachedPeopleSearch == peopleSearch && cachedFriendFilter == friendFilter) return;
        peopleManagement = management; peopleGrants = plugin.Friends.Grants;
        cachedPeopleSearch = peopleSearch; cachedFriendFilter = friendFilter;
        peopleFriends = management.Keys.Where(k => k.Role == "reader").OrderBy(k => k.Label, StringComparer.OrdinalIgnoreCase).ToArray();
        peopleClients = management.Keys.Where(k => k.Role == "publisher").OrderBy(k => k.Label, StringComparer.OrdinalIgnoreCase).ToArray();
        peopleAccessStates.Clear();
        foreach (var friend in peopleFriends)
        {
            var grants = plugin.Friends.Grants.Where(g => g.ReaderId == friend.Id && management.Sources.Any(s => s.Id == g.SourceId) && (g.Items == null || g.Items.Length > 0)).ToArray();
            peopleAccessStates[friend.Id] = plugin.Friends.GrantsOwner != plugin.Store.Owner ? 0 : grants.Any(g => g.CanRequest)
                ? grants.Any(g => !g.CanRequest) ? 4 : 1 : grants.Length > 0 ? 2 : 3;
        }
        matchingFriends = peopleFriends.Where(k => k.Label.Contains(peopleSearch.Trim(), StringComparison.OrdinalIgnoreCase)
            && (friendFilter == 0 || FriendAccessState(k.Id) == friendFilter || friendFilter == 1 && FriendAccessState(k.Id) == 4)).ToArray();
    }
    // Empty selected-item grants do not imply visible stock.
    private int FriendAccessState(string reader) => peopleAccessStates.GetValueOrDefault(reader);
    private static string AccessStateLabel(int state) => state switch { 1 => "Can request", 2 => "View only", 3 => "No item access", 4 => "Mixed access", _ => "Access not loaded" };
    private void DrawFriendsWorkspace(StoreManagement management)
    {
        TraderStyle.Section($"{management.Name} · {peopleFriends.Length} friends");
        if (BeginStoreFilters("FriendFilters"))
        {
            if (TraderStyle.SearchField("##FindFriend", "Find a friend…", ref peopleSearch)) RebuildPeople(management);
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1);
            if (ImGui.Combo("##FriendFilter", ref friendFilter, "All friends\0Can request\0View only\0No item access\0")) RebuildPeople(management);
            TraderStyle.Tooltip("Filter item access"); ImGui.EndTable();
        }
        if (plugin.Friends.GrantsOwner != plugin.Store.Owner) ImGui.TextDisabled("Refresh to load permissions before editing.");
        if (matchingFriends.Length == 0)
        {
            TraderStyle.EmptyState(peopleFriends.Length == 0 ? "Invite your first friend" : "No matching friends",
                peopleFriends.Length == 0 ? "Create an invitation above. You choose their items before they can shop." : "Try another name or access filter."); return;
        }
        var selected = matchingFriends.FirstOrDefault(k => k.Id == selectedFriend) ?? matchingFriends[0];
        selectedFriend = selected.Id;
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(740);
        var height = Math.Max(TraderStyle.Px(300), ImGui.GetContentRegionAvail().Y - TraderStyle.Px(8));
        if (wide)
        {
            if (ImGui.BeginTable("FriendWorkspace", 2, ImGuiTableFlags.SizingFixedFit))
            {
                ImGui.TableSetupColumn("Friends", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(250));
                ImGui.TableSetupColumn("Access", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                if (ImGui.BeginChild("FriendList", new Vector2(0, height), true))
                {
                    var rowHeight = Math.Max(TraderStyle.Px(56), ImGui.GetTextLineHeight() * 2 + TraderStyle.Px(20));
                    var start = Math.Clamp((int)(ImGui.GetScrollY() / rowHeight) - 1, 0, matchingFriends.Length);
                    var end = Math.Min(matchingFriends.Length, start + (int)(height / rowHeight) + 3);
                    var origin = ImGui.GetCursorPosY();
                    ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
                    for (var i = start; i < end; i++)
                    {
                        ImGui.SetCursorPosY(origin + i * rowHeight); var friend = matchingFriends[i];
                        if (TraderStyle.NavButton(friend.Id, friend.Label, AccessStateLabel(FriendAccessState(friend.Id)), friend.Id == selectedFriend))
                        { selectedFriend = friend.Id; selected = friend; }
                    }
                    ImGui.PopStyleVar();
                    ImGui.SetCursorPosY(origin + matchingFriends.Length * rowHeight); ImGui.Dummy(new(0, 1));
                }
                ImGui.EndChild(); ImGui.TableNextColumn();
                if (ImGui.BeginChild("FriendDetail", new Vector2(0, height))) DrawFriendDetail(selected, management);
                ImGui.EndChild(); ImGui.EndTable();
            }
        }
        else
        {
            TraderStyle.FieldLabel("Selected friend");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##SelectedFriend", selected.Label))
            {
                foreach (var friend in matchingFriends)
                    if (ImGui.Selectable(friend.Label + "##" + friend.Id, friend.Id == selectedFriend)) { selectedFriend = friend.Id; selected = friend; }
                ImGui.EndCombo();
            }
            DrawFriendDetail(selected, management);
        }
    }
    private void DrawFriendDetail(StoreKey friend, StoreManagement management)
    {
        ImGui.PushID(friend.Id); TraderStyle.Section(friend.Label);
        var state = FriendAccessState(friend.Id);
        TraderStyle.Badge(AccessStateLabel(state), state == 1 ? TraderStyle.Success : state is 2 or 4 ? TraderStyle.Information : TraderStyle.Gold);
        TraderStyle.Tooltip("Summary across supplying clients. Check each client below for its exact permission.");
        ImGui.TextDisabled($"Invited {friend.CreatedAt.ToLocalTime():d}");
        if (plugin.Friends.GrantsOwner != plugin.Store.Owner)
        { ImGui.TextWrapped("Refresh to load this friend's access before making changes."); ImGui.PopID(); return; }
        ImGui.Spacing(); TraderStyle.Section("Access by supplying client");
        if (management.Sources.Length == 0)
        {
            ImGui.TextWrapped("Connect a supplying client, then choose the items this friend may see.");
            if (TraderStyle.SecondaryButton("Add supplying client")) { invitePc = true; accessLabel = ""; openInvite = true; }
        }
        foreach (var source in management.Sources)
        {
            ImGui.PushID(source.Id); ImGui.Separator();
            var grant = plugin.Friends.Grants.FirstOrDefault(g => g.ReaderId == friend.Id && g.SourceId == source.Id);
            var stock = management.Offers?.FirstOrDefault(o => o.SourceId == source.Id)?.Items ?? [];
            TraderStyle.Section(source.Label);
            var hasItems = grant != null && (grant.Items == null || grant.Items.Length > 0);
            var label = !hasItems ? "No item access" : grant!.CanRequest ? "Can request" : "View only";
            TraderStyle.Badge(label, !hasItems ? TraderStyle.Muted : grant!.CanRequest ? TraderStyle.Success : TraderStyle.Information);
            ImGui.TextWrapped(grant == null ? "Choose the items to share." : grant.Items == null
                ? $"All items · {stock.Length} published · includes future additions" : $"{grant.Items.Length} selected items · new items stay hidden");
            if (grant?.Items is { Length: > 0 } items) ImGui.TextWrapped(FriendItemSummary(friend.Id, source.Id, items, stock));
            ImGui.BeginDisabled(plugin.Store.Busy || plugin.Friends.Busy || plugin.Friends.GrantsOwner != plugin.Store.Owner);
            if (TraderStyle.SecondaryButton(grant == null ? "Choose access…" : "Edit access…")) BeginAccessEditor(friend, source, grant, stock);
            ImGui.EndDisabled(); ImGui.PopID();
        }
        ImGui.Spacing(); ImGui.Separator(); DrawRevokeAccess(friend); ImGui.PopID();
    }
    private void DrawSupplyingClients(StoreManagement management)
    {
        TraderStyle.Section($"{peopleClients.Length} supplying clients");
        TraderStyle.SearchField("##FindSupplier", "Find a supplying client…", ref clientSearch);
        if (plugin.Store.Publisher == null)
        {
            ImGui.BeginDisabled(plugin.Store.Busy);
            if (TraderStyle.SecondaryButton("Use this client to supply")) plugin.QueueAction(() => plugin.Store.CreateKey("publisher", "This client", true));
            ImGui.EndDisabled();
        }
        if (peopleClients.Length == 0) TraderStyle.EmptyState("No supplying clients", "Add a client above, then publish its provider characters and items in My stock.");
        var matches = 0;
        foreach (var client in peopleClients)
        {
            if (!client.Label.Contains(clientSearch.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            matches++; ImGui.PushID(client.Id); ImGui.Separator();
            var stock = management.Offers?.FirstOrDefault(o => o.SourceId == client.SourceId)?.Items ?? [];
            TraderStyle.Section(client.Label);
            TraderStyle.Badge(stock.Length == 0 ? "No published items" : $"{stock.Length} published items", stock.Length == 0 ? TraderStyle.Gold : TraderStyle.Success);
            var users = plugin.Friends.Grants.Count(g => g.SourceId == client.SourceId && (g.Items == null || g.Items.Length > 0));
            ImGui.TextWrapped($"Shared with {users} friend(s)");
            DrawRevokeAccess(client); ImGui.PopID();
        }
        if (matches == 0 && peopleClients.Length > 0) ImGui.TextDisabled("No matching clients.");
        if (plugin.Store.Publisher != null && TraderStyle.SecondaryButton("Open this client's My stock")) OpenStorePage(StorePage.Stock);
    }
    private void DrawInvitationDialog()
    {
        var service = plugin.Store;
        if (openInvite) { ImGui.OpenPopup("Store invitation"); openInvite = false; }
        ImGui.SetNextWindowSize(new(Math.Min(TraderStyle.Px(560), ImGui.GetIO().DisplaySize.X - TraderStyle.Px(32)), Math.Min(TraderStyle.Px(450), ImGui.GetIO().DisplaySize.Y - TraderStyle.Px(48))), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal("Store invitation", ImGuiWindowFlags.NoResize)) return;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        var generated = service.GeneratedCode.Length > 0 && service.GeneratedRole is "reader" or "publisher";
        if (generated)
        {
            var friend = service.GeneratedRole == "reader";
            TraderStyle.Section(service.GeneratedLabel, friend ? "Friend invitation ready" : "Client setup code ready");
            TraderStyle.Badge("Private code", TraderStyle.Success);
            ImGui.TextWrapped(friend ? "Send this code privately. Your friend pastes it in Stores → People & PCs → Store connections."
                : "Paste this code in Stores → People & PCs → Store connections on the game client that will supply stock.");
            if (TraderStyle.PrimaryButton("Copy code")) { ImGui.SetClipboardText(service.GeneratedCode); notice = $"Code copied for {service.GeneratedLabel}."; }
            if (friend)
            {
                ImGui.TextWrapped("Next: choose their item access. Creating an invitation does not share any items.");
                ImGui.BeginDisabled(service.Busy || service.Management?.Keys.Any(k => k.Id == service.GeneratedKeyId) != true);
                if (TraderStyle.SecondaryButton("Choose friend's access"))
                {
                    selectedFriend = service.GeneratedKeyId; peopleSearch = ""; friendFilter = 0; cachedFriendFilter = -1;
                    plugin.Config.Ui.StorePeopleView = 0; plugin.Save(); ImGui.CloseCurrentPopup();
                }
                ImGui.EndDisabled();
            }
            ImGui.TextWrapped("The code stays available here until dismissed.");
            if (TraderStyle.SecondaryButton("Close")) ImGui.CloseCurrentPopup();
            TraderStyle.NextAction("Dismiss code"); if (TraderStyle.SmallAction("Dismiss code")) { service.DismissCode(); ImGui.CloseCurrentPopup(); }
            TraderStyle.Tooltip("Hides this code from the screen. Access remains valid. Codes cannot be retrieved later.");
        }
        else
        {
            TraderStyle.Section(invitePc ? "Add a supplying client" : "Invite a friend", invitePc
                ? "One code per FFXIV instance, including instances on this PC." : "Create their invitation, then choose what they can access.");
            TraderStyle.FieldLabel(invitePc ? "Client name" : "Friend's name");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##InvitationLabel", invitePc ? "Client name, e.g. Second account" : "Friend's name", ref accessLabel, 80);
            if (service.Error.Length > 0) UiTone.Wrapped(TraderStyle.Danger, service.Error);
            ImGui.BeginDisabled(service.Busy || string.IsNullOrWhiteSpace(accessLabel));
            if (TraderStyle.PrimaryButton(invitePc ? "Create setup code" : "Create invitation"))
            { var label = accessLabel.Trim(); var role = invitePc ? "publisher" : "reader"; plugin.QueueAction(() => service.CreateKey(role, label, false)); }
            ImGui.EndDisabled(); TraderStyle.NextAction("Cancel"); if (TraderStyle.SecondaryButton("Cancel")) ImGui.CloseCurrentPopup();
            if (service.Busy) ImGui.TextDisabled("Creating access…");
        }
        ImGui.PopTextWrapPos(); ImGui.EndPopup();
    }
    private void DrawStoreConnections()
    {
        var service = plugin.Store;
        TraderStyle.Section("Connect with a code"); TraderStyle.NextAction("Help");
        StoreHelp("StoreCodeHelp", "Which code?", "A friend invitation lets you shop. A supplying client code publishes stock from this game instance. An owner code manages the store. A store creation invitation creates a separate shop. Store access does not pair clients for your own transfer jobs; use the main Connections tab for that.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##storeCode", "Paste your private store code…", ref code, 4096, ImGuiInputTextFlags.Password))
        { try { parsed = StoreAccess.Parse(code); } catch { parsed = null; } }
        if (parsed != null) TraderStyle.Section(parsed.DisplayName, AccessName(parsed.Role));
        else if (code.Length > 0) UiTone.Wrapped(TraderStyle.Gold, "Paste the complete code beginning with ashe-store:v1:.");
        if (parsed?.Role == "setup")
        {
            TraderStyle.FieldLabel("Store name");
            ImGui.SetNextItemWidth(-1); ImGui.InputTextWithHint("##newStoreName", "Your new store's name", ref newStoreName, 80);
            if (service.Owner != null || service.Publisher != null) UiTone.Wrapped(TraderStyle.Gold, "This client already manages or supplies a store. Create the new store on its owner's client.");
        }
        ImGui.BeginDisabled(service.Busy || parsed == null || service.SetupPending || parsed.Role == "setup" && (string.IsNullOrWhiteSpace(newStoreName) || service.Owner != null || service.Publisher != null));
        if (TraderStyle.PrimaryButton(parsed?.Role == "setup" ? "Create my store" : "Connect code"))
        {
            var saved = code; var setup = parsed?.Role == "setup"; var name = newStoreName;
            code = ""; parsed = null; shopLoadedIdentity = ""; peopleLoaded = false;
            plugin.QueueAction(() => { if (setup) service.CreateStore(saved, name); else service.Import(saved); });
        }
        ImGui.EndDisabled(); if (service.Busy) ImGui.TextWrapped(service.Status);
        if (service.SetupPending)
        {
            UiTone.Wrapped(TraderStyle.Gold, $"Setup for {service.SetupName} is saved.");
            ImGui.BeginDisabled(service.Busy); if (TraderStyle.PrimaryButton("Finish store setup")) plugin.QueueAction(service.ResumeStoreSetup); ImGui.EndDisabled();
        }
        ImGui.Spacing(); ImGui.Separator(); TraderStyle.Section("Connected on this client");
        if (service.Owner == null && service.Publisher == null && service.Readers.Count == 0)
            TraderStyle.EmptyState("No store connections", "Ask a friend for their shop invitation, or your hosting administrator for a store creation invitation.");
        if (service.Owner is { } owner) DrawConnectionRow(service.Management?.Name ?? owner.DisplayName, "Store owner", "Manage friends and supplying clients");
        if (service.Publisher is { } publisher)
        {
            DrawConnectionRow(publisher.DisplayName, "Supplying client", "Publishes this client's provider stock");
            if (TraderStyle.SecondaryButton("Choose providers & items")) OpenStorePage(StorePage.Stock);
        }
        if (service.Owner != null && service.Publisher == null)
        {
            ImGui.BeginDisabled(service.Busy);
            if (TraderStyle.PrimaryButton("Use this client to supply")) plugin.QueueAction(() => service.CreateKey("publisher", "This client", true));
            ImGui.EndDisabled();
        }
        foreach (var reader in service.Readers)
        {
            DrawConnectionRow(reader.DisplayName, "Shop access", "Item permissions are managed by this store's owner"); ImGui.PushID(reader.Url);
            if (TraderStyle.SecondaryButton("Open shop")) { shopAccess = reader; shopLoadedIdentity = ""; OpenStorePage(StorePage.Shop); }
            ImGui.PopID();
        }
        if (service.Management?.Hosting is { } allowance)
        { ImGui.Separator(); ImGui.TextWrapped($"Store allowance · {allowance.MaxPublishers} clients · {allowance.MaxReaders} friends · {allowance.State}"); }
    }
    private static void DrawConnectionRow(string name, string role, string detail)
    { ImGui.Spacing(); TraderStyle.Section(name); TraderStyle.Badge(role, TraderStyle.Information); ImGui.TextWrapped(detail); }
    private static string AccessName(string role) => role switch { "owner" => "Store owner", "publisher" => "Supplying client", "setup" => "Create a new store", _ => "Friend invitation" };
    private void DrawRevokeAccess(StoreKey key)
    {
        ImGui.BeginDisabled(plugin.Store.Busy || plugin.Friends.Busy);
        if (TraderStyle.ConfirmButton("Revoke" + key.Id, key.Role == "publisher" ? "Remove client…" : "Remove friend…", $"Remove {key.Label}?", key.Role == "publisher"
                ? "This revokes the client code and removes its published stock. Finish its active deliveries first. Historical records are kept."
                : "This revokes their invitation and all shop and delivery access. Finish active deliveries first. Historical records are kept.", "Remove access"))
        { var id = key.Id; plugin.QueueAction(() => plugin.Store.Revoke(id)); }
        ImGui.EndDisabled();
    }
}
