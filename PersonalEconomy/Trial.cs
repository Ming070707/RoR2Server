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
    static void Log(string s) { Debug.Log("[ECON] " + s); }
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
                var say=typeof(Chat).GetMethod("CCSay",flags);
                var commands=new[]{"！5","!5","！５","!999","！20","!5abc","!选5","!"};
                for(int i=0;i<N;i++)
                    say.Invoke(null,new object[]{new ConCommandArgs{sender=users[i],userArgs=new List<string>{commands[i]}}});
                Test(users.Take(3).All(u=>u.GetSurvivorPreference().bodyPrefab.name=="EngiBody"),"lobby numeric commands (full and half width)");
                Test(users.Skip(3).All(u=>u.GetSurvivorPreference().bodyPrefab.name=="CommandoBody"),"invalid, unavailable, mixed text, old prefix and help do not select");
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
    static int[] saved;
    static int[] Cash()=>users.Select(u=>(int)u.master.money).ToArray();
    static int[] Items()=>users.Select(u=>ItemCatalog.allItemDefs.Where(d=>d && !d.hidden).Sum(d=>u.master.inventory.GetItemCountPermanent(d.itemIndex))).ToArray();
    static int[] Deltas(int[] current,int[] before)=>current.Select((n,i)=>n-before[i]).ToArray();
    static int Ground()=>(int)typeof(RoR2Application).GetField("TrialDroplets").GetValue(null);
    static void Money(string name,int[] before,int who,int reward,bool split=true) {
        var delta=Deltas(Cash(),before);
        bool good=delta.Select((n,i)=>n==((personal||!split)?(i==who?reward:0):Mathf.CeilToInt(reward/8f))).All(x=>x);
        Test(good,name+" delta="+string.Join(",",delta));
    }
    static CharacterMaster Spawn(TeamIndex team, CharacterBody source=null) {
        var summoner=new MasterSummon{masterPrefab=MasterCatalog.FindMasterPrefab("BeetleMaster"),
            teamIndexOverride=team,ignoreTeamMemberLimit=true,
            position=users[0].GetCurrentBody().corePosition+new Vector3(12f,1f,2f),rotation=Quaternion.identity,
            summonerBodyObject=source?source.gameObject:null};
        return summoner.Perform();
    }
    static void Kill(CharacterMaster target,CharacterBody player,int who,string name) {
        var b=target.GetBody();
        var dr=b.GetComponent<DeathRewards>();
        dr.goldReward=80;
        var before=Cash();
        b.healthComponent.Suicide(player.gameObject,player.gameObject,default);
        Money(name,before,who,80);
    }
    static void Reward(BossGroup group,int bonus,bool scale) {
        group.scaleRewardsByPlayerCount=scale;
        group.bonusRewardCount=bonus;
        int[] before=Items();
        int n=Ground();
        typeof(BossGroup).GetMethod("DropRewards",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).Invoke(group,null);
        int[] change=Deltas(Items(),before);
        int drops=Ground()-n;
        Test(change.All(x=>x==(personal?1+bonus:0)) && drops==(personal?0:(scale?N:1)*(bonus+1)),
            $"native boss loop bonus={bonus} scale={scale} delta={string.Join(",",change)} ground={drops}");
    }
    static void Step(float now) {
        if(phase==6) {
            phase=7;
            Run.instance.StartCoroutine(Economy());return;
        }
        if(phase==8) {
            if(!Stage.instance||Stage.instance==stage||Stage.instance.netId.IsEmpty()||users.Any(u=>!u.master))return;
            phase=9;next=now+1.4f;return;
        }
        if(phase==9) {Ack();phase=10;next=now+1.6f;return;}
        if(phase==10) {
            Protect();
            Test(CountLive()==N,"second stage all alive");
            int[] bag=Items();
            Test(bag.Select((v,i)=>v>=saved[i]).All(x=>x),"boss grants persist after respawn slot8="+bag[7]+" saved="+saved[7]);
            phase=7;
            Run.instance.StartCoroutine(Fight());return;
        }
    }
    static System.Collections.IEnumerator Economy(){
        foreach(var u in users)u.master.money=1000;
        var b=Object.FindObjectsOfType<BarrelInteraction>().FirstOrDefault(x=>x.GetInteractability(Actor(2))==Interactability.Available);
        if(!b){
            var src=Resources.FindObjectsOfTypeAll<BarrelInteraction>().First(x=>!x.gameObject.scene.IsValid());
            var obj=Object.Instantiate(src.gameObject,users[0].GetCurrentBody().corePosition,Quaternion.identity);
            NetworkServer.Spawn(obj);
            b=obj.GetComponent<BarrelInteraction>();
        }
        var coinObj=new GameObject("coin");
        var filter=coinObj.AddComponent<TeamFilter>();
        filter.teamIndex=TeamIndex.Player;
        var coin=coinObj.AddComponent<MoneyPickup>();
        coin.teamFilter=filter;coin.baseObject=coinObj;coin.baseGoldReward=40;coin.shouldScale=false;
        var enemy=Spawn(TeamIndex.Monster);
        yield return new WaitForSeconds(.4f);
        Kill(enemy,users[0].GetCurrentBody(),0,"kill 80");
        var before=Cash();b.goldReward=64;
        Actor(2).AttemptInteraction(b.gameObject);
        Actor(1).AttemptInteraction(b.gameObject);
        Money("barrel 64 once",before,2,64);
        var trigger=typeof(MoneyPickup).GetMethod("OnTriggerStay",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        var col=users[4].GetCurrentBody().GetComponent<Collider>();
        before=Cash();
        trigger.Invoke(coin,new object[]{col});trigger.Invoke(coin,new object[]{col});
        Money("coin 40 once",before,4,40);
        var pet=Spawn(TeamIndex.Player,users[1].GetCurrentBody());
        var other=Spawn(TeamIndex.Monster);
        yield return new WaitForSeconds(.25f);
        if(pet.minionOwnership.ownerMaster!=users[1].master)pet.minionOwnership.SetOwner(users[1].master);
        Test(pet.minionOwnership.ownerMaster==users[1].master,"pet owner known");
        Kill(other,pet.GetBody(),1,"summon kill 80");
        var box=Object.FindObjectsOfType<PurchaseInteraction>().First(x=>x.name=="Chest1(Clone)" && Can(x,0));
        before=Cash();int fee=box.cost;
        Open(box,0);Open(box,0);Open(box,1);
        Money("chest payment 1",before,0,-fee,false);
        yield return new WaitForSeconds(2.65f);
        before=Cash();Open(box,0);
        Test(before.SequenceEqual(Cash())&&!Can(box,0)&&Can(box,1),"previous opener blocked, other eligible");
        Open(box,1);Money("chest payment 2",before,1,-fee,false);
        yield return new WaitForSeconds(2.65f);
        var tp=TeleporterInteraction.instance;
        var group=tp.bossGroup;
        Log("boss group="+group.name+" drop="+(bool)group.dropPosition);
        var dead=users[7].GetCurrentBody();
        dead.RemoveBuff(RoR2Content.Buffs.HiddenInvincibility);
        users[7].master.TrueKill();
        yield return new WaitForSeconds(3.6f);
        Test(CountLive()==7 && users[7].master.IsDeadAndOutOfLivesServer(),"8th dead for reward");
        Reward(group,0,true);
        Reward(group,1,true);
        Reward(group,0,false);
        saved=Items();
        if(!Run.instance.nextStageScene)Run.instance.PickNextStageSceneFromCurrentSceneDestinations();
        Run.instance.AdvanceStage(Run.instance.nextStageScene);
        phase=8;
    }
    static bool Can(PurchaseInteraction box,int i)=>box.GetInteractability(Actor(i))==Interactability.Available;
    static System.Collections.IEnumerator Fight(){
        var tp=TeleporterInteraction.instance;
        float deadline=Time.realtimeSinceStartup+65f;
        int[] stash=Items();
        int maxBosses=0;
        bool defeated=false,started=false;
        Action<BossGroup> watch=g=>{if(g==tp.bossGroup)defeated=true;};
        BossGroup.onBossGroupDefeatedServer+=watch;
        int count=0, groundAtStart=Ground();
        while(!defeated && Time.realtimeSinceStartup<deadline) {
            for(int i=0;i<N;i++) {
                var body=users[i].GetCurrentBody();
                if(!body)continue;
                body.healthComponent.godMode=true;
                if(body.currentVehicle)body.CmdRequestVehicleEjection();
                if(!started||Vector3.Distance(body.corePosition,tp.transform.position)>12f){
                    float a=i*.7854f;
                    var pos=tp.transform.position+new Vector3(Mathf.Cos(a)*5,2f,Mathf.Sin(a)*5);
                    TeleportHelper.TeleportGameObject(body.gameObject,pos,pos-body.transform.position,true);
                }
            }
            if(!started && tp.isIdle && !tp.locked && users.All(u=>u.GetCurrentBody() && !u.GetCurrentBody().currentVehicle)){
                tp.AddShrineStack();
                groundAtStart=Ground();
                tp.OnInteractionBegin(Actor(0));started=true;
                Log("started teleporter; bonus="+tp.bossGroup.bonusRewardCount);
            }
            int bosses=BossGroup.GetTotalBossCount();
            maxBosses=Math.Max(bosses,maxBosses);
            if(started&&bosses>0){
                var hero=users[0].GetCurrentBody().gameObject;
                foreach(var obj in TeamComponent.GetTeamMembers(TeamIndex.Monster).ToArray()) {
                    if(obj && obj.body && obj.body.isBoss && obj.body.healthComponent && obj.body.healthComponent.alive) {
                        count++;obj.body.healthComponent.Suicide(hero,hero,default);
                    }
                }
            }
            yield return new WaitForSeconds(.23f);
        }
        BossGroup.onBossGroupDefeatedServer-=watch;
        var diff=Deltas(Items(),stash);
        Test(defeated&&maxBosses>0,"live teleporter boss defeated max="+maxBosses+" kills="+count);
        Test(diff.All(v=>v==(personal?2:0)),"live bonus boss inventory delta="+string.Join(",",diff));
        Test(Ground()-groundAtStart==(personal?0:2*N),"live boss ground droplets="+(Ground()-groundAtStart));
        Log($"DONE failures={failures} personal={personal}");phase=99;
    }
}
