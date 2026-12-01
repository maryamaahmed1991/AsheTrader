using AsheTrader.Core.Store;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private bool peopleLoaded;
    private bool invitePc;
    private string newStoreName="";
    private string peopleSearch="";
    private void RefreshPeople()
    {
        if(plugin.Store.Owner==null)return;
        peopleLoaded=true;
        if(!plugin.Store.Busy)plugin.QueueAction(plugin.Store.RefreshManagement);
        if(!plugin.Friends.Busy)plugin.QueueAction(plugin.Friends.RefreshGrants);
    }
    private void DrawPeople()
    {
        var service=plugin.Store;
        TraderStyle.Guide("People & PCs","Choose who can shop, what they can request, and which PCs supply it.");
        var connected=service.Owner!=null||service.Publisher!=null||service.Readers.Count>0;
        if(!connected||ImGui.CollapsingHeader("Connect another store or PC###StoreConnectCode"))
        {
            if(TraderStyle.BeginCard("ConnectStore"))
            {
                ImGui.TextUnformatted("Join a store or create your own");ImGui.SameLine();
                StoreHelp("AccessKinds","Which code do I need?","Friends receive a friend invitation: it lets them browse, and you can grant delivery requests below. Each of your supplying PCs needs its own publisher code. Keep your owner code private; it manages the store and its invitations. Access is saved using your operating system's credential encryption.");
                ImGui.SetNextItemWidth(-1);
                if(ImGui.InputTextWithHint("##storeCode","Paste your private code…",ref code,4096,ImGuiInputTextFlags.Password))
                {try{parsed=StoreAccess.Parse(code);}catch{parsed=null;}}
                if(parsed!=null)ImGui.TextWrapped($"{parsed.DisplayName} · {AccessName(parsed.Role)}");
                else if(code.Length>0)UiTone.Wrapped(UiTone.Warning,"Paste the complete code beginning with ashe-store:v1:.");
                if(parsed?.Role=="setup")
                {
                    ImGui.TextWrapped("This invitation creates your own private store and connects this PC to supply it. No Cloudflare setup is needed.");
                    ImGui.SetNextItemWidth(-1);ImGui.InputTextWithHint("##newStoreName","Your store name",ref newStoreName,80);
                    if(service.Owner!=null||service.Publisher!=null)UiTone.Wrapped(UiTone.Warning,"This PC already manages or supplies a store. Use the new owner's PC to create theirs.");
                }
                ImGui.BeginDisabled(service.Busy||parsed==null||service.SetupPending||parsed.Role=="setup"&&(string.IsNullOrWhiteSpace(newStoreName)||service.Owner!=null||service.Publisher!=null));
                if(TraderStyle.PrimaryButton(parsed?.Role=="setup"?"Create my store":"Connect invitation"))
                {var saved=code;var setup=parsed?.Role=="setup";var name=newStoreName;code="";parsed=null;shopLoadedIdentity="";peopleLoaded=false;plugin.QueueAction(()=>{if(setup)service.CreateStore(saved,name);else service.Import(saved);});}
                ImGui.EndDisabled();
                if(!connected&&parsed==null)ImGui.TextWrapped("To shop, ask a store owner for a friend invitation. To supply your own friends, ask the hosting administrator for a store creation invitation.");
            }
            TraderStyle.EndCard();
        }
        if(service.SetupPending)
        {
            UiTone.Wrapped(UiTone.Warning,$"Setup for {service.SetupName} is saved. Retry to finish connecting the same store.");
            ImGui.BeginDisabled(service.Busy);if(TraderStyle.PrimaryButton("Finish store setup"))plugin.QueueAction(service.ResumeStoreSetup);ImGui.EndDisabled();
        }
        if(connected)
        {
            if(TraderStyle.BeginCard("ConnectedStoreAccess"))
            {
                TraderStyle.Section("Connected on this PC");
                if(service.Owner is {} owner)ImGui.TextWrapped($"My store · {service.Management?.Name??owner.DisplayName}");
                if(service.Publisher is {} publisher)ImGui.TextWrapped($"Supplying from this PC · {publisher.DisplayName}");
                foreach(var reader in service.Readers)ImGui.TextWrapped($"Shopping access · {reader.DisplayName}");
                if(service.Publisher!=null&&TraderStyle.PrimaryButton("Choose providers & items"))OpenStorePage(StorePage.Stock);
                if(service.Management?.Hosting is {} allowance)ImGui.TextWrapped($"Hosting: {allowance.State} · Up to {allowance.MaxPublishers} supplying PCs and {allowance.MaxReaders} friends");
                if(service.Readers.Count>0&&TraderStyle.SecondaryButton("Open shop"))OpenStorePage(StorePage.Shop);
                if(service.Owner!=null&&service.Publisher==null)
                {
                    ImGui.BeginDisabled(service.Busy);
                    if(TraderStyle.PrimaryButton("Use this PC to supply items"))plugin.QueueAction(()=>service.CreateKey("publisher","This PC",true));
                    ImGui.EndDisabled();
                }
            }
            TraderStyle.EndCard();
        }
        if(service.Busy)ImGui.TextWrapped(service.Status);
        if(service.Owner==null)return;
        if(!peopleLoaded&&!service.Busy&&!plugin.Friends.Busy)RefreshPeople();
        if(TraderStyle.BeginCard("InviteToStore"))
        {
            TraderStyle.Section("Add someone");
            ImGui.BeginDisabled(service.Busy);
            if(TraderStyle.Choice("InviteFriend","Friend",UiIcon.Person,!invitePc))invitePc=false;
            ImGui.SameLine();if(TraderStyle.Choice("InvitePC","My other client",UiIcon.Clients,invitePc))invitePc=true;
            ImGui.SetNextItemWidth(-1);ImGui.InputTextWithHint("##accessLabel",invitePc?"PC name, e.g. Second PC":"Friend's name",ref accessLabel,80);
            ImGui.BeginDisabled(string.IsNullOrWhiteSpace(accessLabel));
            if(TraderStyle.PrimaryButton(invitePc?"Create PC setup code":"Create friend invitation"))
            {var label=accessLabel;var role=invitePc?"publisher":"reader";plugin.QueueAction(()=>service.CreateKey(role,label,false));}
            ImGui.EndDisabled();ImGui.EndDisabled();
            if(service.GeneratedCode.Length>0&&service.GeneratedRole!="setup")
            {
                UiTone.Wrapped(UiTone.Good,service.GeneratedRole=="reader"?"Invitation ready. Choose this friend's items below, then send the code privately.":"PC code ready. Connect it in People & PCs on the supplying PC.");
                if(TraderStyle.PrimaryButton("Copy invitation / setup code")){ImGui.SetClipboardText(service.GeneratedCode);notice="Code copied. Share it only with the intended person or PC.";}
                ImGui.SameLine();if(TraderStyle.ActionButton("Done##dismissCode"))service.DismissCode();
            }
        }
        TraderStyle.EndCard();
        TraderStyle.Section("Friends and supplying PCs");
        ImGui.BeginDisabled(service.Busy||plugin.Friends.Busy);
        if(TraderStyle.ActionButton("Refresh people & access"))RefreshPeople();
        ImGui.EndDisabled();ImGui.SameLine();
        StoreHelp("StorePermissions","Who sees what?","New friends see no stock until you grant access. Choose a supplying PC, then selected items or all its items. The same choices control catalogue visibility and delivery requests. Selected items never automatically include newly published items. Existing readers retain their old catalogue visibility until you edit their access. Finish active deliveries before changing item permissions.");
        if(service.Management is not {} management)return;
        if(management.Keys.Length>5){ImGui.SetNextItemWidth(-1);ImGui.InputTextWithHint("##peopleSearch","Find a friend or PC…",ref peopleSearch,100);}
        foreach(var key in management.Keys.Where(k=>k.Role=="reader"))
        {
            if(!key.Label.Contains(peopleSearch,StringComparison.OrdinalIgnoreCase))continue;
            ImGui.PushID(key.Id);
            if(ImGui.CollapsingHeader($"{key.Label} · {FriendAccessSummary(key,management)}###StoreFriend"))
            {
                if(management.Sources.Length==0)ImGui.TextWrapped("Add a supplying PC before granting delivery requests.");
                ImGui.BeginDisabled(service.Busy||plugin.Friends.Busy);
                foreach(var source in management.Sources)
                {
                    DrawFriendItemAccess(key,source,management);
                }
                ImGui.EndDisabled();
                DrawRevokeAccess(key);
            }
            ImGui.PopID();
        }
        foreach(var key in management.Keys.Where(k=>k.Role=="publisher"))
        {
            if(!key.Label.Contains(peopleSearch,StringComparison.OrdinalIgnoreCase))continue;
            ImGui.PushID(key.Id);
            if(ImGui.CollapsingHeader($"{key.Label} · Supplying PC###StoreSupplierAccess"))
            {
                ImGui.TextWrapped("Choose and publish this PC's items in My stock on that PC.");
                DrawRevokeAccess(key);
            }
            ImGui.PopID();
        }
        if(management.Keys.Length==0)ImGui.TextDisabled("No invitations or supplying PCs yet.");
        if(management.HostingAdmin)DrawHosting();
    }
    private static string AccessName(string role)=>role switch{"owner"=>"Store owner","publisher"=>"Supplying PC","setup"=>"Create a new store",_=>"Friend invitation"};
    private void DrawRevokeAccess(StoreKey key)
    {
        ImGui.BeginDisabled(plugin.Store.Busy||plugin.Friends.Busy);
        if(TraderStyle.SmallAction("Remove access…"))revoke=key.Id;
        if(revoke==key.Id)
        {
            UiTone.Wrapped(UiTone.Warning,key.Role=="publisher"?"Remove this PC and its published stock?":"Revoke this invitation, including catalogue and delivery access?");
            if(TraderStyle.DangerButton("Remove access now")){var id=key.Id;revoke=null;plugin.QueueAction(()=>plugin.Store.Revoke(id));}
            ImGui.SameLine();if(TraderStyle.ActionButton("Keep access"))revoke=null;
        }
        ImGui.EndDisabled();
    }
}
