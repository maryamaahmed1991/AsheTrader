using AsheTrader.Core.Store;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private string hostingInviteLabel="",hostingSearch="",hostingEdit="",hostingConfirm="";
    private int hostingPcs=2,hostingFriends=10,hostingQueue=5,hostingDaily=100000,hostingDays=7;
    private int editPcs,editFriends,editQueue,editDaily;

    private void DrawHosting(bool standalone = false)
    {
        var service=plugin.Store;
        ImGui.Spacing();
        if(!standalone&&!ImGui.CollapsingHeader("Hosting administration · approve other store owners###HostingAdmin"))return;
        TraderStyle.Section("Hosted stores");
        TraderStyle.NextAction("Help");StoreHelp("HostingIsolation","Your service, separate stores","Only you can authorize new stores on this service. Each owner manages their own stock and friends. These invitations create independent stores. They do not grant access to your inventory, invoices, PCs or hosting controls. Each store has its own credentials. Suspending a store blocks new supplies and requests while allowing existing deliveries to finish. Usage below is operational usage, not a Cloudflare bill or guaranteed spending cap.");
        ImGui.BeginDisabled(service.Busy);
        if(TraderStyle.SecondaryButton("Refresh hosted stores"))plugin.QueueAction(service.RefreshHosting);
        if(service.Hosting is {} overview)ImGui.TextWrapped($"{overview.Stores.Count(s=>s.State!="revoked")} / {overview.StoreLimit} store slots · Usage today (UTC)");
        if(ImGui.CollapsingHeader("Invite a store owner###NewHostingInvitation"))
        {
            TraderStyle.FieldLabel("Owner name");
            ImGui.SetNextItemWidth(-1);ImGui.InputTextWithHint("##hostingLabel","Who is this invitation for?",ref hostingInviteLabel,80);
            ImGui.TextWrapped($"One use · Expires in {hostingDays} days · {hostingPcs} supplying PCs · {hostingFriends} friends");
            if(ImGui.CollapsingHeader("Adjust invitation limits###HostingInviteLimits"))
            {
                HostingLimits(ref hostingPcs,ref hostingFriends,ref hostingQueue,ref hostingDaily);
                TraderStyle.FieldLabel("Expires after (days)");
                ImGui.SetNextItemWidth(TraderStyle.Px(180));ImGui.InputInt("##HostingDays",ref hostingDays);hostingDays=Math.Clamp(hostingDays,1,30);
            }
            ImGui.BeginDisabled(string.IsNullOrWhiteSpace(hostingInviteLabel)||service.Hosting?.Stores.Count(s=>s.State!="revoked")>=20);
            if(TraderStyle.PrimaryButton("Create store invitation"))
            {
                var label=hostingInviteLabel;var pcs=hostingPcs;var friends=hostingFriends;var queue=hostingQueue;var daily=hostingDaily;var days=hostingDays;
                plugin.QueueAction(()=>service.CreateHostingInvitation(label,pcs,friends,queue,daily,days));
            }
            ImGui.EndDisabled();
        }
        if(service.GeneratedRole=="setup"&&service.GeneratedCode.Length>0)
        {
            UiTone.Wrapped(UiTone.Good,$"Store invitation ready · Expires {service.InvitationExpiresAt?.ToLocalTime():g}");
            if(TraderStyle.PrimaryButton("Copy store invitation")){ImGui.SetClipboardText(service.GeneratedCode);notice="Store invitation copied. Send it privately to the approved store owner.";}
            TraderStyle.NextAction("Done");if(TraderStyle.SecondaryButton("Done##hostingCode"))service.DismissCode();
            ImGui.TextWrapped("They paste it in Stores → People & PCs, enter their store name, and choose Create my store.");
        }
        ImGui.Separator();
        ImGui.SetNextItemWidth(-1);ImGui.InputTextWithHint("##hostingSearch","Find a store or invited owner…",ref hostingSearch,100);
        if(service.Hosting is not {} view)ImGui.TextDisabled("Refresh hosted stores to see invitations, limits and usage.");
        else if(view.Stores.Length==0)ImGui.TextWrapped("No hosted stores yet. Create an invitation above to approve your first store owner.");
        else foreach(var store in view.Stores)
        {
            if(!(store.Name+store.Label).Contains(hostingSearch,StringComparison.OrdinalIgnoreCase))continue;
            ImGui.PushID(store.Id);
            var state=store.State=="invited"&&store.ExpiresAt<DateTimeOffset.UtcNow?"expired":store.State;
            var title=string.IsNullOrWhiteSpace(store.Name)?store.Label:$"{store.Name} · {store.Label}";
            if(ImGui.CollapsingHeader($"{title} · {state}###HostedStore"))
            {
                ImGui.TextWrapped($"{store.MaxPublishers} PCs · {store.MaxReaders} friends · {store.MaxQueued} queued/active requests");
                ImGui.TextWrapped($"Today: {store.Requests:N0} / {store.DailyRequests:N0} API requests · {store.RowsRead:N0} rows read · {store.RowsWritten:N0} rows written");
                if(store.RedeemedAt==null)ImGui.TextWrapped($"Invitation expires {store.ExpiresAt.ToLocalTime():g}");
                if(store.State!="revoked")
                {
                    var target=store.RedeemedAt==null?"revoked":store.State=="active"?"suspended":"active";
                    var action=target=="revoked"?"Revoke invitation":target=="suspended"?"Suspend new activity":"Restore access";
                    if(TraderStyle.SecondaryButton(action+"…"))hostingConfirm=store.Id;
                    if(hostingConfirm==store.Id)
                    {
                        UiTone.Wrapped(UiTone.Warning,target=="revoked"?"This invitation will no longer create a store.":target=="suspended"?"Block new publications, invitations and jobs? Existing deliveries may finish; records are kept.":"Allow this store to publish stock and accept new requests again?");
                        if(TraderStyle.PrimaryButton("Confirm")){hostingConfirm="";plugin.QueueAction(()=>service.UpdateHostedStore(store,target,store.MaxPublishers,store.MaxReaders,store.MaxQueued,store.DailyRequests));}
                        TraderStyle.NextAction("Cancel");if(TraderStyle.SecondaryButton("Cancel##hostingState"))hostingConfirm="";
                    }
                    if(hostingEdit!=store.Id&&TraderStyle.SecondaryButton("Edit limits…"))
                    {hostingEdit=store.Id;editPcs=store.MaxPublishers;editFriends=store.MaxReaders;editQueue=store.MaxQueued;editDaily=store.DailyRequests;}
                    if(hostingEdit==store.Id)
                    {
                        HostingLimits(ref editPcs,ref editFriends,ref editQueue,ref editDaily);
                        ImGui.TextWrapped("Lower limits do not delete existing PCs or friends. New additions wait until usage is below the limit.");
                        if(TraderStyle.PrimaryButton("Save limits"))
                        {var pcs=editPcs;var friends=editFriends;var queue=editQueue;var daily=editDaily;hostingEdit="";plugin.QueueAction(()=>service.UpdateHostedStore(store,store.State,pcs,friends,queue,daily));}
                        TraderStyle.NextAction("Cancel");if(TraderStyle.SecondaryButton("Cancel##hostingLimits"))hostingEdit="";
                    }
                }
            }
            ImGui.PopID();
        }
        ImGui.EndDisabled();
    }
    private static void HostingLimits(ref int pcs,ref int friends,ref int queue,ref int daily)
    {
        TraderStyle.FieldLabel("Supplying PCs");
        ImGui.SetNextItemWidth(TraderStyle.Px(180));ImGui.InputInt("##HostingPcs",ref pcs);pcs=Math.Clamp(pcs,1,8);
        TraderStyle.FieldLabel("Friend invitations");
        ImGui.SetNextItemWidth(TraderStyle.Px(180));ImGui.InputInt("##HostingFriends",ref friends);friends=Math.Clamp(friends,1,100);
        TraderStyle.FieldLabel("Queued and active requests");
        ImGui.SetNextItemWidth(TraderStyle.Px(180));ImGui.InputInt("##HostingQueue",ref queue);queue=Math.Clamp(queue,1,20);
        TraderStyle.FieldLabel("API requests per UTC day");
        ImGui.SetNextItemWidth(TraderStyle.Px(220));ImGui.InputInt("##HostingDaily",ref daily,10000,100000);daily=Math.Clamp(daily,1000,1000000);
    }
}
