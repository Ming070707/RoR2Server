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
    public long packets, bytes;
    public override bool TransportSend(byte[] data, int count, int channel, out byte error)
    {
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
    static NetworkUser[] users;
    static Stage stage;
    static readonly List<BenchPeer> peers = new List<BenchPeer>();
    static readonly HashSet<NetworkUserId> ids = new HashSet<NetworkUserId>();
    static void Log(string s) { Debug.Log("[CHEST] " + s); }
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
    static bool personal;
    static void Test(bool ok,string name) {
        if(!ok) failures++;
        Log((ok?"OK ":"FAIL ")+name);
    }
    static void Ack() {
        foreach(var u in users) {
            if(!u.connectionToClient.isReady) NetworkServer.SetClientReady(u.connectionToClient);
            u.CmdAcknowledgeStage(Stage.instance.netId);
            if(!u.GetCurrentBody())u.master.CmdRespawn("");
        }
        Log("MAP "+Stage.instance.sceneDef.baseSceneName);
    }
    static void Protect(){
        foreach(var u in users){
            u.GetCurrentBody().AddBuff(RoR2Content.Buffs.HiddenInvincibility);
            u.master.money=100000;
        }
    }
    static Interactor Actor(int i)=>users[i].GetCurrentBody().GetComponent<Interactor>();
    static void Open(PurchaseInteraction box, int i)=>Actor(i).AttemptInteraction(box.gameObject);
    public static void Tick() {
        float now=Time.realtimeSinceStartup;
        if(phase==99 || now<next)return;
        if(Environment.GetEnvironmentVariable("ROR2_LAB")!="local-only")throw new Exception("not isolated");
        next=now+.18f;
        foreach(var p in peers)p.FlushChannels();
        if(phase==0) {
            if(!PreGameController.instance||!NetworkServer.active)return;
            personal=Environment.GetEnvironmentVariable("SIDE")=="personal";
            Test(typeof(ItemDef).Assembly.GetType("ShareItemPatch.Patcher")==null,"no share patch");
            phase++;
        }
        if(joined<N){Join();next=now+(joined==N?1.6f:.24f);return;}
        switch(phase) {
            case 1:
                users=peers.Select(p=>NetworkUser.readOnlyInstancesList.Single(u=>u.connectionToClient==p)).ToArray();
                var flags=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
                typeof(Chat).GetMethod("CCSay",flags).Invoke(null,new object[]{new ConCommandArgs{sender=users[1],userArgs=new List<string>{"!5"}}});
                Test(users[1].GetSurvivorPreference().bodyPrefab.name=="EngiBody","lobby command");
                break;
            case 2:
                var vote=Object.FindObjectsOfType<VoteController>().FirstOrDefault(v=>v.GetVoteCount()==N && v.enabled);
                if(!vote)return;
                foreach(var u in users)u.CmdSubmitVote(vote.gameObject,0);
                Test(Enumerable.Range(0,N).All(i=>vote.GetVote(i).receivedVote),"8 ready votes");
                break;
            case 3:
                if(!Run.instance||!Stage.instance||Stage.instance.netId.IsEmpty()||users.Any(u=>!u.master))return;
                stage=Stage.instance;next=now+1.6f;
                break;
            case 4:
                Ack();next=now+1.4f;
                break;
            case 5:
                Test(CountLive()==N,"8 live players");
                Protect();
                break;
            default:
                Step(now);return;
        }
        phase++;
    }
    static PurchaseInteraction box;
    static float t0;
    static void Step(float now) {
        if(phase==6){
            foreach(var group in Resources.FindObjectsOfTypeAll<PurchaseInteraction>().Where(x=>x.GetComponent<ChestBehavior>() || x.GetComponent<OptionChestBehavior>() || x.GetComponent<RouletteChestController>() || x.name.ToLower().Contains("chest")).GroupBy(x=>x.name.Replace("(Clone)",""))){
                var x=group.First();
                var m=x.GetComponent<EntityStateMachine>();
                var ch=x.GetComponent<ChestBehavior>();
                var actions=Enumerable.Range(0,x.onPurchase.GetPersistentEventCount()).Select(i=>x.onPurchase.GetPersistentMethodName(i));
                Log($"KIND {group.Key} x{group.Count()} {x.displayNameToken} {x.costType}/{x.cost} {m?.initialStateType.stateType?.Name}/{m?.mainStateType.stateType?.Name}/{ch?.openState.stateType?.Name} {string.Join(",",actions)} regular={(bool)ch} option={(bool)x.GetComponent<OptionChestBehavior>()} roulette={(bool)x.GetComponent<RouletteChestController>()}");
            }
            box=Object.FindObjectsOfType<PurchaseInteraction>().First(x=>x.GetComponent<ChestBehavior>() && x.costType==CostTypeIndex.Money && x.available);
            Log("BOX "+box.name+" comps="+string.Join(",",box.GetComponents<Component>().Select(c=>c.GetType().Name)));
            t0=now;
            Log("pre="+box.GetInteractability(Actor(0))+" observers="+box.GetComponent<NetworkIdentity>().observers.Count);
            Open(box,0);
            phase++;
        }
        if(!box){Log("GONE");phase=99;return;}
        var c=box.GetComponent<ChestBehavior>();
        Log($"S t={now-t0:F2} {box.GetComponent<EntityStateMachine>().state} avail={box.available} cost={box.cost} money={users[0].master.money} drop={c.dropCount} open={c.isChestOpened} valid={c.currentPickup.isValid}");
        if(now>t0+3.5f)phase=99;
    }
}
