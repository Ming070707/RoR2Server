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
    static float next, readyAt, reportAt, sinceStage, lastShot, lastMove, lastExit;
    static int round, shots, maxMobs, maxBosses, joined, votes;
    static bool voted, acknowledged, aligned, activated, confirmed, done;
    static Stage stage;
    static float lastReport, lastFixed;
    static long bytesAt;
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
    static void Lobby(float now)
    {
        if (!PreGameController.instance || !NetworkServer.active) return;
        if (joined < N)
        {
            if (NetworkUser.readOnlyInstancesList.Count != joined) throw new Exception("unexpected player count");
            Join();
            readyAt = now + 2;
            next = now + .55f;
            return;
        }
        if (now < readyAt || voted) return;
        var ballot = Object.FindObjectsOfType<VoteController>().FirstOrDefault(v=>v.GetVoteCount()==N && v.enabled);
        if (!ballot)
        {
            if (now>=reportAt) { Log("waiting for ballot voters=" + string.Join(",",Object.FindObjectsOfType<VoteController>().Select(v=>v.GetVoteCount().ToString()))); reportAt=now+4; }
            return;
        }
        foreach (var u in NetworkUser.readOnlyInstancesList) u.CmdSubmitVote(ballot.gameObject, 0);
        votes = Enumerable.Range(0,ballot.GetVoteCount()).Count(i=>ballot.GetVote(i).receivedVote);
        voted = true;
        Log($"BALLOT users={joined} votes={votes} connecting={NetworkManagerSystem.singleton.GetConnectingClientCount()} ready={peers.Count(p=>p.isReady)}");
        if (votes != N) throw new Exception("vote mismatch");
    }
    public static void Tick()
    {
        float now = Time.realtimeSinceStartup;
        if(done) return;
        if (confirmed && aligned) Movement.Step();
        if(now<next) return;
        next = now + .1f;
        foreach (var p in peers) p.FlushChannels();
        if (!Run.instance) { Lobby(now); return; }
        var current = Stage.instance;
        if (!current || !current.sceneDef || current.netId.IsEmpty()) return;
        if (stage != current)
        {
            stage = current;
            round++;
            sinceStage = now;
            acknowledged = aligned = activated = confirmed = false;
            maxMobs=maxBosses=0;
            lastFixed = Time.fixedTime;
            lastReport = now;
            bytesAt = peers.Sum(p=>p.bytes);
            Log($"STAGE index={round} map={stage.sceneDef.baseSceneName} users={NetworkUser.readOnlyInstancesList.Count} participating={Run.instance.participatingPlayerCount} cleared={Run.instance.stageClearCount}");
        }
        if (now-sinceStage < 1.5f) return;
        var users=NetworkUser.readOnlyInstancesList;
        if (!acknowledged && users.Count==N && users.All(u=>u.master))
        {
            acknowledged = true;
            foreach (var u in users)
            {
                if (!u.connectionToClient.isReady) NetworkServer.SetClientReady(u.connectionToClient);
                u.CmdAcknowledgeStage(stage.netId);
                if (!u.GetCurrentBody()) u.master.CmdRespawn("");
            }
            Log($"ACK stage={round} masters={users.Select(u=>u.master).Distinct().Count()} ready={peers.Count(p=>p.isReady)}");
        }
        var tp=TeleporterInteraction.instance;
        var run=Run.instance;
        int live=CountLive();
        var mobs=TeamComponent.GetTeamMembers(TeamIndex.Monster);
        int bosses=BossGroup.GetTotalBossCount();
        maxMobs=Math.Max(maxMobs,mobs.Count);
        maxBosses=Math.Max(maxBosses,bosses);
        if (now>=reportAt)
        {
            long bytes=peers.Sum(p=>p.bytes);
            float dt = now-lastReport;
            string tpState=tp ? tp.activationState+"-"+tp.chargeFraction.ToString("0.00") : "none";
            Log($"SAMPLE stage={round} users={users.Count} ready={peers.Count(p=>p.isReady)} ack={users.Count(u=>u.serverIsClientLoaded)} part={run.participatingPlayerCount} living={run.livingPlayerCount} bodies={live} mobs={mobs.Count} bosses={bosses} tp={tpState} clock={(Time.fixedTime-lastFixed)/dt:F2} tx={(bytes-bytesAt)*8/dt/1000000:F3} shots={shots}");
            lastReport=now; lastFixed=Time.fixedTime; bytesAt=bytes; reportAt=now+5;
        }
        bool full=users.Count==N && live==N && run.participatingPlayerCount==N && run.livingPlayerCount==N &&
            users.All(u=>ids.Contains(u.id) && u.serverIsClientLoaded && u.connectionToClient.isReady) &&
            users.Select(u=>u.GetCurrentBody()).Distinct().Count()==N && peers.All(p=>p.packets>0);
        if (full && !confirmed)
        {
            confirmed=true;
            Log($"VERIFIED stage={round} map={stage.sceneDef.baseSceneName} participants={N} distinctBodies={live} ready={N} ack={N} transports={peers.Count(p=>p.packets>0)} cleared={run.stageClearCount}");
        }
        if (!full || !tp) return;
        Combat(now,tp);
        if (round>=2 && now-sinceStage>20 && run.stageClearCount>=1)
        {
            Log($"PASS join={joined} votes={votes} stages={round} cleared={run.stageClearCount} alive={live} minPackets={peers.Min(p=>p.packets)} shots={shots}");
            done=true;
        }
    }
    static void Combat(float now,TeleporterInteraction tp)
    {
        int i=0;
        bool move=now-sinceStage>8 && (!aligned || now-lastMove>3);
        bool fire=now-lastShot>.19f;
        foreach (var u in NetworkUser.readOnlyInstancesList)
        {
            var body=u.GetCurrentBody();
            body.healthComponent.godMode=true;
            if (now-sinceStage>6 && body.currentVehicle) body.CmdRequestVehicleEjection();
            if (move)
            {
                float a=6.2831853f*(i/8f)+now*.1f;
                var pos=tp.transform.position + new Vector3(Mathf.Cos(a)*5f,2.1f,Mathf.Sin(a)*5f);
                TeleportHelper.TeleportGameObject(body.gameObject,pos,pos-body.transform.position,true);
            }
            if (fire)
            {
                CharacterBody enemy=null;
                float best=1000000f;
                foreach(var member in TeamComponent.GetTeamMembers(TeamIndex.Monster))
                {
                    var b=member.body;
                    if (!b || !b.healthComponent || !b.healthComponent.alive) continue;
                    float d=(body.corePosition-b.corePosition).sqrMagnitude;
                    if (d<best) {best=d; enemy=b;}
                }
                var aim=enemy ? (enemy.corePosition-body.aimOrigin).normalized : body.transform.forward;
                var shot=new BulletAttack {owner=body.gameObject,weapon=body.gameObject,origin=body.aimOrigin,aimVector=aim,
                    maxDistance=180f,damage=body.damage*1.2f,force=10f,radius=.45f};
                shot.Fire();
                shots++;
            }
            i++;
        }
        if(move) { aligned=true;lastMove=now; }
        if(fire) lastShot=now;
        if(round>1 || now-sinceStage<14) return;
        var actor=NetworkUser.readOnlyInstancesList[0].GetCurrentBody().GetComponent<Interactor>();
        if (tp.isIdle && !activated && actor && !tp.locked &&
            NetworkUser.readOnlyInstancesList.All(u=>!u.GetCurrentBody().currentVehicle &&
                Vector3.Distance(u.GetCurrentBody().corePosition,tp.transform.position)<15f))
        {
            activated=true;
            tp.OnInteractionBegin(actor);
            Log("TELEPORTER interaction started");
        }
        if (tp.isCharged && actor && now-lastExit>8)
        {
            lastExit=now;
            Log($"EXIT charged={tp.chargeFraction:F2} maxMobs={maxMobs} maxBosses={maxBosses} alive={CountLive()}");
            tp.OnInteractionBegin(actor);
        }
    }
}

// Client-authoritative movement input for the eight local peers.
public static class Movement
{
    static float nextSkill;
    static int bursts;
    static void Secondary(TeleporterInteraction tp, float now)
    {
        if (!tp.isCharging || now<nextSkill) return;
        var targets=TeamComponent.GetTeamMembers(TeamIndex.Monster).Where(m=>m.body && m.body.isBoss && m.body.healthComponent.alive).ToList();
        if (targets.Count==0) return;
        nextSkill=now+3f;
        int i=0;
        foreach (var u in NetworkUser.readOnlyInstancesList)
        {
            var b=u.GetCurrentBody();
            if (!b) continue;
            var target=targets[i++%targets.Count].body;
            var pt=target.mainHurtBox ? target.mainHurtBox.transform.position : target.corePosition;
            var shot=new BulletAttack {owner=b.gameObject,weapon=b.gameObject,origin=b.aimOrigin,aimVector=(pt-b.aimOrigin).normalized,
                maxDistance=180f,damage=b.damage*5f,force=35f,radius=.9f,stopperMask=LayerIndex.world.mask};
            shot.Fire();
            bursts++;
        }
    }
    static float next, nextReport, hits, damage, kills;
    static Movement()
    {
        GlobalEventManager.onServerDamageDealt += r=>{ if (r.attackerTeamIndex==TeamIndex.Player && r.victimTeamIndex==TeamIndex.Monster){hits++; damage+=r.damageDealt;} };
        GlobalEventManager.onCharacterDeathGlobal += r=>{ if(r.victimTeamIndex==TeamIndex.Monster)kills++; };
    }
    public static void Step()
    {
        float now=Time.realtimeSinceStartup;
        var tp=TeleporterInteraction.instance;
        if (!tp || !Stage.instance || now<next || (!tp.isCharging && !tp.isIdle)) return;
        next=now+.05f;
        Secondary(tp,now);
        int count=0,seated=0,inside=0,transforms=0;
        float distance=0;
        foreach (var u in NetworkUser.readOnlyInstancesList)
        {
            var b=u.GetCurrentBody();
            if (!b) continue;
            if (b.currentVehicle) {seated++; b.CmdRequestVehicleEjection();}
            if (tp.isCharging && tp.holdoutZoneController.IsBodyInChargingRadius(b)) inside++;
            distance=Mathf.Max(distance,Vector3.Distance(b.corePosition,tp.transform.position));
            var x=b.GetComponent<CharacterNetworkTransform>();
            float a=count*0.78539816f + now*.33f;
            count++;
            var pos=tp.transform.position+new Vector3(6*Mathf.Cos(a),2.2f,6*Mathf.Sin(a));
            var forward=new Vector3(-Mathf.Sin(a),0,Mathf.Cos(a));
            if (x)
            {
                transforms++;
                x.PushSnapshot(new CharacterNetworkTransform.Snapshot {
                    serverTime=NetworkManagerSystem.singleton.serverFixedTime,
                    position=pos, rotation=Quaternion.LookRotation(forward),
                    moveVector=forward, aimDirection=forward, groundNormal=Vector3.up, isGrounded=true
                });
            }
        }
        if(now>nextReport)
        {
            Debug.Log($"[LAB] MOVE snapshots={transforms} seated={seated} radiusCount={inside} maxDistance={distance:F1} zoneRadius={tp.holdoutZoneController.currentRadius:F1} chargeRate={tp.holdoutZoneController.currentChargeRateServer:F3}");
            var enemy=TeamComponent.GetTeamMembers(TeamIndex.Monster).Where(m=>m.body && m.body.isBoss).Select(m=>m.body).FirstOrDefault();
            string hp=enemy ? $"{enemy.healthComponent.combinedHealth:F0}/{enemy.healthComponent.fullCombinedHealth:F0}" : "none";
            float dist=enemy ? Vector3.Distance(enemy.corePosition,tp.transform.position) : -1f;
            Debug.Log($"[LAB] DAMAGE observedHits={hits} secondary={bursts} total={damage:F0} defeated={kills} bossHp={hp} bossDist={dist:F1}");
            nextReport=now+5;
        }
    }
}
