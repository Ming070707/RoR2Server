using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;
using RoR2;
using RoR2.Networking;
using Object = UnityEngine.Object;

// Independent in-process UNet peers. Serialize per-client updates normally, then
// count and discard at the transport boundary. No Steam credentials or sockets.
public sealed class BenchPeer : NetworkConnection
{
    public int hints;
    public long packets, bytes;
    public override bool TransportSend(byte[] data, int count, int channel, out byte error)
    {
        var line=System.Text.Encoding.UTF8.GetString(data,0,count);
        if(line.Contains("[试玩]")){ hints++; if(connectionId==1)Debug.Log("[CHOICE] message="+line.Substring(line.IndexOf("[试玩]")).Split('\0')[0].Replace('\n',' ')); }
        packets++;
        bytes += count;
        error = 0;
        return true;
    }
}
public static class Lab
{
    const int N = 8;
    static float next;
    static int joined, phase, failures;
    static readonly List<BenchPeer> peers = new List<BenchPeer>();
    static readonly HashSet<NetworkUserId> ids = new HashSet<NetworkUserId>();
    static void Log(string s) { Debug.Log("[LAB] " + s); }
    static int CountLive() => NetworkUser.readOnlyInstancesList.Count(u=>u.GetCurrentBody() && u.GetCurrentBody().healthComponent.alive);
    static void Join()
    {
        var nm = NetworkManagerSystem.singleton;
        if (nm.maxConnections < N) throw new Exception("server cap " + nm.maxConnections);
        int i = peers.Count + 1;
        var peer = new BenchPeer();
        peer.Initialize("127.0.0." + (i + 1), NetworkServer.serverHostId, i, NetworkServer.hostTopology);
        if (!NetworkServer.AddExternalConnection(peer)) throw new Exception("peer rejected " + i);
        peers.Add(peer);
        NetworkServer.SetClientReady(peer);
        var writer = new NetworkWriter();
        var msg = typeof(NetworkManagerSystem).GetNestedType("AddPlayerMessage",System.Reflection.BindingFlags.NonPublic);
        ((MessageBase)Activator.CreateInstance(msg)).Serialize(writer);
        nm.OnServerAddPlayer(peer, 0, new NetworkReader(writer.ToArray()));
        var user = NetworkUser.readOnlyInstancesList.Single(u=>u.connectionToClient == peer);
        if (!ids.Add(user.id)) throw new Exception("duplicate identity");
        user.CmdSetBodyPreference(BodyCatalog.FindBodyIndex("CommandoBody"));
        joined++;
        Log($"JOIN slot={i} unique={ids.Count} users={NetworkUser.readOnlyInstancesList.Count} cap={nm.maxConnections}");
    }
    static void Verify(bool ok,string what) {
        if(!ok) failures++;
        Log((ok?"OK ":"FAIL ")+what);
    }
    static void Say(NetworkUser u,string s) {
        var binding=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public;
        typeof(Chat).GetMethod("CCSay",binding).Invoke(null,new object[]{new ConCommandArgs{sender=u,userArgs=new List<string>{s}}});
    }
    static string Role(NetworkUser u)=>u.GetSurvivorPreference()?.bodyPrefab?.name ?? "missing";
    static int[] counts;
    static int[] hints;
    public static void Tick() {
        if(Environment.GetEnvironmentVariable("ROR2_LAB")!="local-only") throw new InvalidOperationException();
        var now=Time.realtimeSinceStartup;
        if(phase==99||now<next)return;
        next=now+.75f;
        foreach(var peer in peers)peer.FlushChannels();
        if(phase==0) {
            if(!PreGameController.instance||!NetworkServer.active)return;
            int n=0;
            foreach(var d in SurvivorCatalog.orderedSurvivorDefs.Where(x=>x && !x.hidden && x.bodyPrefab)) {
                var dlc=d.GetRequiredExpansion();
                Log($"ROLE {++n} {d.displayNameToken} {d.cachedName} {d.bodyPrefab.name} locked={(bool)d.unlockableDef} dlc={(dlc?dlc.name:"base")}");
            }
            phase=1;
        }
        if(joined<N){Join();next=now+(joined==N?2f:.3f);return;}
        var users=peers.Select(p=>NetworkUser.readOnlyInstancesList.Single(u=>u.connectionToClient==p)).ToArray();
        var u0=users[0];
        switch(phase){
            case 1:
                counts=users.Select(u=>u.unlockables?.Count??0).ToArray();
                hints=peers.Select(p=>p.hints).ToArray();
                Log($"ready={peers.Count(p=>p.isReady)} authed={users.Count(u=>u.authed)} unlocks={counts.Sum()} welcome={hints.Sum()}");
                Verify(hints.All(h=>h==1),"one private welcome per player");
                Say(u0,"hello");Say(u0,"！");
                break;
            case 2:
                Verify(peers[0].hints==hints[0]+1&&peers.Skip(1).Select(p=>p.hints).SequenceEqual(hints.Skip(1)),"private help");
                Say(u0,"!999");
                break;
            case 3:
                Verify(users.All(u=>Role(u)=="CommandoBody"),"invalid input ignored");
                var cmds=new[]{"！15","！16","！18","！20","!15","!16","!18","!20"};
                for(int i=0;i<N;i++)Say(users[i],cmds[i]);
                break;
            case 4:
                Verify(users.All(u=>Role(u)=="CommandoBody"),"accounts without expansions cannot use DLC");
                Say(u0,"！5");
                break;
            case 5:
                Verify(Role(u0)=="EngiBody" && users.Skip(1).All(u=>Role(u)=="CommandoBody"),"selection restricted to sender");
                for(int i=1;i<N;i++)Say(users[i],i%2==1?"!5":"！５");
                break;
            case 6:
                Verify(users.All(u=>Role(u)=="EngiBody"),"8 selections "+string.Join(",",users.Select(Role)));
                var ballot=Object.FindObjectsOfType<VoteController>().FirstOrDefault(v=>v.GetVoteCount()==N&&v.enabled);
                if(!ballot)return;
                foreach(var u in users)u.CmdSubmitVote(ballot.gameObject,0);
                Verify(Enumerable.Range(0,N).All(i=>ballot.GetVote(i).receivedVote),"8 ready votes");
                break;
            case 7:
                if(!Run.instance||!Stage.instance||Stage.instance.netId.IsEmpty()||users.Any(u=>!u.master))return;
                next=now+2;
                break;
            case 8:
                foreach(var u in users) {
                    if(!u.connectionToClient.isReady)NetworkServer.SetClientReady(u.connectionToClient);
                    u.CmdAcknowledgeStage(Stage.instance.netId);
                    if(!u.GetCurrentBody())u.master.CmdRespawn("");
                }
                next=now+2;
                break;
            case 9:
                Log("SPAWNS "+string.Join(",",users.Select(u=>u.GetCurrentBody()?.name??"none")));
                Verify(CountLive()==N&&users.All(u=>u.GetCurrentBody().bodyIndex==BodyCatalog.FindBodyIndex("EngiBody")),"8 live engineers");
                Say(u0,"!1");
                Verify(Role(u0)=="EngiBody","in-run change blocked");
                Verify(users.Select(u=>u.unlockables?.Count??0).SequenceEqual(counts),"unchanged unlocks");
                Log($"DONE failures={failures}");
                phase=99;return;
        }
        phase++;
    }
}
