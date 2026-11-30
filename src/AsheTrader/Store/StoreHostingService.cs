using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AsheTrader.Core.Store;

namespace AsheTrader.Store;

internal sealed partial class StoreService
{
    public HostingOverview? Hosting { get; private set; }
    public bool SetupPending => credentials.PendingSetup != null;
    public string SetupName => credentials.PendingSetup?.Name ?? "";
    public DateTimeOffset? InvitationExpiresAt { get; private set; }

    public void CreateStore(string invitation, string name)
    {
        if(Busy)return;
        if(Owner!=null||Publisher!=null) {Error="This PC already manages or supplies a store. Create the new store on its owner's PC.";return;}
        if(!credentialsHealthy) {Error="Unlock the saved credentials before creating a store.";return;}
        try
        {
            var access=StoreAccess.Parse(invitation);
            if(access.Role!="setup"||string.IsNullOrWhiteSpace(name)||name.Trim().Length>80||name.Any(char.IsControl))
                throw new InvalidOperationException("Use a store creation invitation and a name of 1–80 characters.");
            if(credentials.PendingSetup==null)
            {
                var draft=new StoreSetupPending(access,name.Trim(),Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
                // Do not contact the server unless the recovery identity is safely saved.
                credentials.PendingSetup=draft;
                try {secrets.Save(credentials);}catch {credentials.PendingSetup=null;throw;}
            }
            ResumeStoreSetup();
        }
        catch(InvalidOperationException ex) {Error=ex.Message;}
        catch {Error="Could not save store setup securely. No new store was requested.";}
    }
    public void ResumeStoreSetup()
    {
        if(Busy||credentials.PendingSetup is not {} draft)return;
        if(plugin.Friends.Active!=null||plugin.Friends.HasPendingRequest)
        {Error="Finish the current friend request before connecting a new store.";return;}
        Start(async()=>
        {
            static string Hash(string secret)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
            var result=await api.Send<HostingRedemption>(draft.Invitation,HttpMethod.Post,"v1/hosting/redeem",
                new {name=draft.Name,ownerHash=Hash(draft.OwnerToken),publisherHash=Hash(draft.PublisherToken)},lifetime.Token);
            var owner=new StoreAccess(1,result.Url,draft.OwnerToken,"owner",result.Name);
            owner.Validate();
            if(new Uri(result.Url).GetLeftPart(UriPartial.Authority)!=new Uri(draft.Invitation.Url).GetLeftPart(UriPartial.Authority)
                ||new Uri(result.Url).AbsolutePath=="/")throw new InvalidDataException("Unexpected store address.");
            return ()=>
            {
                // A new store never inherits automatic publication from old local drafts.
                plugin.Friends.SetStockRefresh(false,5);plugin.Friends.SetEnabled(false);
                plugin.Config.Store.AutoPublish=false;plugin.Save();
                var previousOwner=credentials.Owner;var previousPublisher=credentials.Publisher;
                credentials.Owner=owner;credentials.Publisher=owner with {Token=draft.PublisherToken,Role="publisher"};credentials.PendingSetup=null;
                try {secrets.Save(credentials);}
                catch {credentials.Owner=previousOwner;credentials.Publisher=previousPublisher;credentials.PendingSetup=draft;throw new InvalidOperationException("Store created, but access could not be saved. Retry setup to recover the same store.");}
                Management=null;Hosting=null;source=null;Preview=null;
                Status="Your store is ready. Choose providers and items in My stock, then invite friends.";
            };
        },"Creating your private store…");
    }
    public void RefreshHosting()
    {
        if(Owner is not {} owner||Management?.HostingAdmin!=true)return;
        Start(async()=>{var view=await api.Send<HostingOverview>(owner,HttpMethod.Get,"v1/hosting",null,lifetime.Token);return ()=>Hosting=view;},"Refreshing hosted stores…");
    }
    public void CreateHostingInvitation(string label,int publishers,int readers,int queued,int daily,int days)
    {
        if(Owner is not {} owner||Management?.HostingAdmin!=true)return;
        Start(async()=>
        {
            var result=await api.Send<HostingInvitation>(owner,HttpMethod.Post,"v1/hosting/invitations",
                new {label,maxPublishers=publishers,maxReaders=readers,maxQueued=queued,dailyRequests=daily,expiresDays=days},lifetime.Token);
            return ()=>{GeneratedCode=new StoreAccess(1,owner.Url,result.Token,"setup",label).Encode();GeneratedRole="setup";InvitationExpiresAt=result.ExpiresAt;RefreshHosting();};
        },"Creating a one-use store invitation…");
    }
    public void UpdateHostedStore(HostingStore store,string state,int publishers,int readers,int queued,int daily)
    {
        if(Owner is not {} owner||Management?.HostingAdmin!=true)return;
        Start(async()=>{await api.Send<JsonElement>(owner,HttpMethod.Put,$"v1/hosting/stores/{store.Id}",new {state,maxPublishers=publishers,maxReaders=readers,maxQueued=queued,dailyRequests=daily},lifetime.Token);
            return ()=>RefreshHosting();},"Updating hosted store access…");
    }
}
