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
        if(phase==7){foreach(var peer in peers)peer.FlushChannels();return;}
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
    static PurchaseInteraction fresh;
    static void Step(float now){
        if(phase>=8){
            if(phase==8){if(!Stage.instance || Stage.instance==stage || Stage.instance.netId.IsEmpty())return;phase++;next=now+1.6f;return;}
            if(phase==9){Ack();phase++;next=now+1.5f;return;}
            if(phase==10){Protect();fresh=FirstBox()??Make("Chest1",users[2].GetCurrentBody().footPosition);phase++;next=now+.4f;return;}
            uint gold=users[0].master.money;
            Open(fresh,0);
            Test(CountLive()==8 && gold-users[0].master.money==fresh.cost,"fresh stage 8 alive and new chest usable");
            Log($"DONE failures={failures} personal={personal}");phase=99;return;
        }
        phase=7;
        Run.instance.StartCoroutine(Checks());
    }
    static PurchaseInteraction Make(string name,Vector3 pos) {
        var original=Resources.FindObjectsOfTypeAll<PurchaseInteraction>().First(x=>x.name==name && !x.gameObject.scene.IsValid());
        var obj=Object.Instantiate(original.gameObject,pos,Quaternion.identity);
        NetworkServer.Spawn(obj);
        return obj.GetComponent<PurchaseInteraction>();
    }
    static int Visibility(PurchaseInteraction x)=>x.GetComponent<NetworkIdentity>().observers.Count;
    static bool Seen(PurchaseInteraction x,int i)=>x.GetComponent<NetworkIdentity>().observers.Contains(peers[i]);
    static bool Can(PurchaseInteraction x,int i)=>x.GetInteractability(Actor(i))==Interactability.Available;
    static string State(PurchaseInteraction x)=>x.GetComponent<EntityStateMachine>().state.GetType().Name;
    static PurchaseInteraction FirstBox()=>Object.FindObjectsOfType<PurchaseInteraction>().FirstOrDefault(x=>x.name=="Chest1(Clone)" && x.available);
    static System.Collections.IEnumerator Checks(){
        var box=FirstBox()??Make("Chest1",users[0].GetCurrentBody().footPosition);
        var origin=box.transform.position;
        var second=Make("Chest1",origin+Vector3.right*2);
        string[] kinds={"Chest2","GoldChest","CategoryChestDamage","CategoryChestUtility","CategoryChestHealing",
            "CategoryChest2Damage Variant","CategoryChest2Utility Variant","CategoryChest2Healing Variant",
            "EquipmentBarrel","Chest1StealthedVariant","Lockbox","LunarChest","CasinoChest"};
        var extras=kinds.Select((n,i)=>Make(n,origin+new Vector3(i*3,1,4))).ToArray();
        yield return new WaitForSeconds(1f);
        var c=box.GetComponent<ChestBehavior>();
        int price=box.cost;
        Test(price>0 && Visibility(box)==8,"original observers="+Visibility(box)+" price="+price);
        users[0].master.money=0;
        Open(box,0);
        Test(box.available && users[0].master.money==0 && !c.isChestOpened,"insufficient funds not used");
        users[0].master.money=100000;
        var drops=new HashSet<int>();
        var generated=new HashSet<int>();
        var info=typeof(PickupDropletController).GetField("createPickupInfo",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        int rounds=personal?8:1;
        for(int i=0;i<rounds;i++){
            var before=users[i].master.money;
            Test(Can(box,i)&&Seen(box,i),"eligible user="+(i+1)+" phase="+State(box));
            var expected=c.currentPickup.pickupIndex;
            var rival=users[(i+1)%8];
            uint other=rival.master.money;
            Open(box,i);
            Open(box,i);
            Open(box,(i+1)%8);
            Test(!box.available && before-users[i].master.money==price && rival.master.money==other,"one charge on racing inputs user="+(i+1));
            int previous=drops.Count;
            var start=Time.time;
            while(Time.time<start+4.5f){
                foreach(var d in Object.FindObjectsOfType<PickupDropletController>()){
                    var data=(GenericPickupController.CreatePickupInfo)info.GetValue(d);
                    if(data.chest==c && drops.Add(d.GetInstanceID())){
                        Test(data.pickup.pickupIndex==expected,"actual rolled pickup="+expected+" slot="+(i+1));
                    }
                }
                foreach(var x in Object.FindObjectsOfType<GenericPickupController>())
                    if(x.chestGeneratedFrom==c)generated.Add(x.GetInstanceID());
                if(Time.time>start+.4f && (box.available || (State(box)=="Opened" && (i==rounds-1))))break;
                yield return new WaitForFixedUpdate();
            }
            yield return new WaitForSeconds(.12f);
            Test(drops.Count==previous+1,"one droplet total="+drops.Count);
            uint old=users[i].master.money;
            Open(box,i);
            if(personal)box.OnInteractionBegin(Actor(i));
            Test(!Can(box,i) && users[i].master.money==old,"duplicate denied after open user="+(i+1));
            Log($"RESULT user={i+1} state={State(box)} ready={box.available} observers={Visibility(box)} time={Time.time-start:F2}");
            if(i<rounds-1) {
                Test(!Seen(box,i) && Visibility(box)==7-i && Can(box,i+1) && box.cost==price,"hidden only from prior buyers");
                if(!box.available){Log("STOP failed to rearm");phase=99;yield break;}
            }
            if(!personal)break;
            if(i==0){
                var m=users[0].master;
                var dead=users[0].GetCurrentBody();
                dead.RemoveBuff(RoR2Content.Buffs.HiddenInvincibility);
                m.TrueKill();
                yield return new WaitForSeconds(3.8f);
                Test(m.IsDeadAndOutOfLivesServer(),"first buyer died");
                m.Respawn(users[2].GetCurrentBody().footPosition,Quaternion.identity,true);
                yield return new WaitForSeconds(.6f);
                Test(users[0].GetCurrentBody() && dead!=users[0].GetCurrentBody(),"new body on respawn");
                Protect();
                uint cash=m.money;
                Open(box,0);
                Test(!Can(box,0)&&m.money==cash && Can(box,1),"revive cannot reset purchase");
            }
        }
        Test(!box.available && Enumerable.Range(0,N).All(i=>!Can(box,i)),"exhausted box stays unavailable");
        Log("DROPS total="+drops.Count+" landed="+generated.Count);
        if(!personal){
            Test(drops.Count==1,"stock chest single use");
            Log($"DONE failures={failures} personal={personal}");phase=99;yield break;
        }
        Test(drops.Count==8,"all 8 paid once and generated 8 drops");
        uint prior=users[0].master.money;
        Open(second,0);
        Test(prior-users[0].master.money==second.cost,"different box can be opened by same user");
        var key=RoR2Content.Items.TreasureCache.itemIndex;
        for(int j=0;j<3;j++)users[j].NetworknetLunarCoins=3;
        users[0].master.inventory.GiveItemPermanent(key,2);
        users[1].master.inventory.GiveItemPermanent(key,2);
        foreach(var extra in extras){
            Log($"EXTRA pre {extra.name} {extra.costType} cost={extra.cost} {extra.GetInteractability(Actor(0))}");
            Open(extra,0);
        }
        var wheel=extras.Last();
        for(int pass=0;pass<2;pass++) {
            var limit=Time.time+7;
            bool stopped=false;
            while(Time.time<limit) {
                if(!stopped && State(wheel)=="Cycling" && wheel.available){
                    Log("WHEEL mid "+wheel.costType+" buyer="+Can(wheel,pass)+" rival="+Can(wheel,2));
                    Test(!Can(wheel,2)&&Can(wheel,pass),"roulette owner can stop");
                    Open(wheel,pass);stopped=true;
                }
                if(stopped && wheel.available && State(wheel)=="Idle" && Time.time>limit-4f)break;
                yield return new WaitForSeconds(.1f);
            }
            foreach(var x in extras){
                if(x.costType==CostTypeIndex.TreasureCacheItem) {
                    var pack=users[pass].master.inventory;
                    int left=pack.GetItemCountPermanent(key);
                    Open(x,pass);
                    Test(left==1 && pack.GetItemCountPermanent(key)==1,"one key consumed, spare retained");
                    if(pass==1){
                        Test(!Can(x,2)&&Seen(x,2),"third user sees lockbox but lacks a key");
                        Open(x,2);
                        users[2].master.inventory.GiveItemPermanent(key,1);
                        Test(Can(x,2),"third user eligible after receiving key");
                    }
                }
                Test(!Can(x,pass) && Can(x,pass+1) && Seen(x,pass+1) && !Seen(x,pass),
                    $"EXTRA {x.name} pass={pass+1} ready={x.available} state={State(x)} observers={Visibility(x)}");
                if(pass==0)Open(x,1);
            }
        }
        var lockbox=extras.First(x=>x.name=="Lockbox(Clone)");
        Open(lockbox,2);
        yield return new WaitForSeconds(2.7f);
        Test(!Seen(lockbox,2) && users[2].master.inventory.GetItemCountPermanent(key)==0,"third key opening actually paid");
        if(!Run.instance.nextStageScene)Run.instance.PickNextStageSceneFromCurrentSceneDestinations();
        Run.instance.AdvanceStage(Run.instance.nextStageScene);
        phase=8;
    }
}
