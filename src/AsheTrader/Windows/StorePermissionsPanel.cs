using System.Numerics;
using AsheTrader.Core.Store;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private (string Reader,string Source)? editingItemAccess;
    private readonly HashSet<FriendAllowedItem> allowedItems=[];
    private int friendItemMode=1; // None / selected / all (including future items).
    private string friendItemFilter="";
    private bool confirmItemAccess;
    private bool friendCanRequest;
    private FriendGrant[]? summaryGrants;
    private StoreManagement? summaryManagement;
    private readonly Dictionary<string,string> permissionSummaries=[];
    private string FriendAccessSummary(StoreKey friend,StoreManagement management)
    {
        if(!ReferenceEquals(summaryGrants,plugin.Friends.Grants)||!ReferenceEquals(summaryManagement,management))
        {
            summaryGrants=plugin.Friends.Grants;summaryManagement=management;permissionSummaries.Clear();
            foreach(var reader in management.Keys.Where(k=>k.Role=="reader"))
            {
                var grants=summaryGrants.Where(g=>g.ReaderId==reader.Id).ToArray();
                var all=grants.Any(g=>g.Items==null);
                var items=grants.SelectMany(g=>g.Items??[]).Distinct().ToArray();
                var names=items.Take(3).Select(i=>(management.Offers??[]).SelectMany(o=>o.Items).FirstOrDefault(s=>s.ItemId==i.ItemId&&s.HighQuality==i.HighQuality)?.Name??$"Item {i.ItemId}");
                permissionSummaries[reader.Id]=grants.Length==0?"No shop access":all?$"All items from {grants.Count(g=>g.Items==null)} PC(s)":items.Length==0?"No items selected":string.Join(", ",names)+(items.Length>3?$" +{items.Length-3}":"");
                if(grants.Length>0) permissionSummaries[reader.Id]+=" · "+(grants.All(g=>g.CanRequest)?"Can request":grants.All(g=>!g.CanRequest)?"View only":"Mixed access");
            }
        }
        return permissionSummaries.GetValueOrDefault(friend.Id,"No delivery access");
    }
    private void DrawFriendItemAccess(StoreKey friend,StoreSource source,StoreManagement management)
    {
        ImGui.PushID(source.Id);
        var grant=plugin.Friends.Grants.FirstOrDefault(g=>g.ReaderId==friend.Id&&g.SourceId==source.Id);
        var stock=management.Offers?.FirstOrDefault(o=>o.SourceId==source.Id)?.Items??[];
        string ItemName(FriendAllowedItem i)=> (stock.FirstOrDefault(s=>s.ItemId==i.ItemId&&s.HighQuality==i.HighQuality)?.Name??$"Item {i.ItemId}")+(i.HighQuality?" HQ":"");
        var summary=grant==null?"No access":grant.Items==null?"All items, including future additions":grant.Items.Length==0?"No items selected":string.Join(", ",grant.Items.Take(4).Select(ItemName))+(grant.Items.Length>4?$" +{grant.Items.Length-4} more":"");
        ImGui.TextWrapped($"{source.Label} · {summary}");
        if(grant!=null)TraderStyle.Badge(grant.CanRequest?"Can request":"View only",grant.CanRequest?TraderStyle.Accent:TraderStyle.Muted);
        if(editingItemAccess!=(friend.Id,source.Id))
        {
            if(TraderStyle.SecondaryButton(grant==null?"Choose items…":"Edit item access…"))
            {
                editingItemAccess=(friend.Id,source.Id);allowedItems.Clear();friendItemFilter="";confirmItemAccess=false;
                friendItemMode=grant?.Items==null&&grant!=null?2:1;
                friendCanRequest=grant?.CanRequest??false;
                if(grant?.Items is {} saved)foreach(var item in saved)allowedItems.Add(item);
            }
            ImGui.PopID();return;
        }
        UiTone.Wrapped(TraderStyle.Muted,$"What may {friend.Label} see from {source.Label}?");
        var inlineModes=ImGui.GetContentRegionAvail().X>=TraderStyle.Px(660);
        if(TraderStyle.Choice("SpecificStock","Selected items",UiIcon.Items,friendItemMode==1)){friendItemMode=1;confirmItemAccess=false;}
        if(inlineModes)ImGui.SameLine();
        if(TraderStyle.Choice("AllStock","All current and future items",UiIcon.Store,friendItemMode==2)){friendItemMode=2;confirmItemAccess=false;}
        if(inlineModes)ImGui.SameLine();
        if(TraderStyle.Choice("NoStock","No access",UiIcon.Close,friendItemMode==0)){friendItemMode=0;confirmItemAccess=false;}
        if(friendItemMode!=0)
        {
            if(TraderStyle.Choice("ViewOnlyAccess","View only",UiIcon.Search,!friendCanRequest)){friendCanRequest=false;confirmItemAccess=false;}
            ImGui.SameLine();
            if(TraderStyle.Choice("RequestAccess","Can request",UiIcon.Send,friendCanRequest)){friendCanRequest=true;confirmItemAccess=false;}
            TraderStyle.Tooltip("Can request lets this friend reserve the selected stock and start automatic delivery. View only never starts a transfer.");
        }
        if(friendItemMode==1)
        {
            ImGui.SetNextItemWidth(-1);ImGui.InputTextWithHint("##permissionSearch","Find an item…",ref friendItemFilter,100);
            if(TraderStyle.SmallAction("Select all currently published")){foreach(var i in stock)allowedItems.Add(new(i.ItemId,i.HighQuality));confirmItemAccess=false;}
            ImGui.SameLine();if(TraderStyle.SmallAction("Select none")){allowedItems.Clear();confirmItemAccess=false;}
            if(stock.Length==0)ImGui.TextWrapped("Publish this PC's delivery stock in My stock first. Existing selections below are preserved.");
            var listHeight=Math.Clamp(stock.Length*ImGui.GetFrameHeightWithSpacing()+TraderStyle.Px(16),TraderStyle.Px(80),TraderStyle.Px(240));
            if(ImGui.BeginChild("AllowedItemList",new Vector2(0,listHeight),true))
            {
                foreach(var item in stock)
                {
                    if(!item.Name.Contains(friendItemFilter,StringComparison.OrdinalIgnoreCase))continue;
                    var identity=new FriendAllowedItem(item.ItemId,item.HighQuality);var selected=allowedItems.Contains(identity);
                    if(ImGui.Checkbox($"{item.Name}{(item.HighQuality?" HQ":"")}##{item.ItemId}-{item.HighQuality}",ref selected))
                    {if(selected)allowedItems.Add(identity);else allowedItems.Remove(identity);confirmItemAccess=false;}
                }
                // Unpublished identities remain editable instead of being silently discarded.
                foreach(var item in allowedItems.Where(a=>!stock.Any(s=>s.ItemId==a.ItemId&&s.HighQuality==a.HighQuality)).ToArray())
                {var selected=true;if(ImGui.Checkbox($"{ItemName(item)} · not currently published",ref selected)){allowedItems.Remove(item);confirmItemAccess=false;}}
            }
            ImGui.EndChild();
            ImGui.TextWrapped($"{allowedItems.Count} selected. Items added to My stock later stay hidden until you select them here.");
        }
        if(!confirmItemAccess&&TraderStyle.PrimaryButton("Review access change"))confirmItemAccess=true;
        if(confirmItemAccess)
        {
            if(friendItemMode==0)UiTone.Wrapped(UiTone.Warning,"Removing access stops active delivery communication immediately. End and reconcile any active delivery first.");
            UiTone.Wrapped(UiTone.Info,$"{friend.Label} will have {(friendItemMode==0?"no access":friendItemMode==2?"access to all current and future items":$"access to {allowedItems.Count} selected item(s)")} from {source.Label}. Incompatible queued requests will be cancelled; active deliveries must finish first.");
            if(friendItemMode!=0)ImGui.TextWrapped(friendCanRequest?"Can request: this friend can reserve these items and start automatic delivery.":"View only: this friend can see these items but cannot request them. Queued requests from this supplier will be cancelled.");
            if(TraderStyle.PrimaryButton("Save access"))
            {
                var items=friendItemMode==2?null:allowedItems.ToArray();var enabled=friendItemMode!=0;var canRequest=friendCanRequest;
                plugin.QueueAction(()=>plugin.Friends.SetGrant(friend.Id,source.Id,enabled,items,canRequest));editingItemAccess=null;confirmItemAccess=false;
            }
        }
        ImGui.SameLine();if(TraderStyle.SecondaryButton("Cancel")){editingItemAccess=null;confirmItemAccess=false;}
        ImGui.Separator();ImGui.PopID();
    }
}
