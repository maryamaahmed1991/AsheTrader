using System.Net;
using AsheTrader.Core.Store;

namespace AsheTrader.Core.Networking;

/// <summary>A temporary, order-scoped HTTPS mailbox can replace LAN transport without changing saved pairing.</summary>
public sealed class WorkflowPeer : IDisposable
{
    private readonly LanPeer lan = new();
    private HostedWorkflowSession? hosted;
    public string? TransportDiagnostics => hosted?.Diagnostics;
    public string? TransportRecoveryFailure => hosted?.RecoveryFailure;
    public bool Hosted => hosted != null;
    public bool HasBackgroundCapacity => !Hosted && lan.HasBackgroundCapacity;
    public bool IsEnabled => Hosted || lan.IsEnabled;
    public bool IsConnected => hosted?.Connected ?? lan.IsConnected;
    public string Status => hosted?.Status ?? lan.Status;
    public int BoundPort => lan.BoundPort;
    public Guid? RemotePeerId => SessionIdentity?.RemotePeerId;
    public (Guid ConnectionId, Guid RemotePeerId)? SessionIdentity => hosted is {} h ? h.Connected ? (h.Connection,h.Remote) : null : lan.SessionIdentity;
    public void StartHost(IPAddress address,int port,string key,Guid local)=>lan.StartHost(address,port,key,local);
    public Task ConnectAsync(IPAddress address,int port,string key,Guid local)=>lan.ConnectAsync(address,port,key,local);
    public void StartHosted(StoreAccess access,FriendOrder order,bool host)
    { Stop(); hosted=new(access,order.Id,host?order.GuestPeer:order.HostPeer); }
    public void Send(PeerMessage message,Guid? expected=null)
    {if(hosted is {} h)h.Send(message,expected);else lan.Send(message,expected);}
    public bool TryReceive(out PeerMessage message,Guid? expected=null)
    {if(hosted is {} h)return h.Receive(out message,expected);return lan.TryReceive(out message,expected);}
    public void Stop(){hosted?.Dispose();hosted=null;lan.Stop();}
    public void Dispose(){Stop();lan.Dispose();}

}
