using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RoR2;
using UnityEngine;
using UnityEngine.Networking;

// The original PurchaseInteraction performs affordability, payment, all item
// effects and the drop. One shared physical chest, with a per-user ledger.
public static class PersonalChests
{
    sealed class Box {
        internal readonly HashSet<NetworkUserId> spent=new HashSet<NetworkUserId>();
        internal ChestBehavior chest;
        internal OptionChestBehavior option;
        internal RouletteChestController roulette;
        internal EntityStateMachine machine;
        internal NetworkUserId buyer;
        internal bool busy, stopping, hide;
        internal int count;
        internal CostTypeIndex payment;
        internal bool IsWheel(string state) => roulette && machine && machine.state!=null &&
            machine.state.GetType().Name==state;
        internal bool CanStop(NetworkUserId id) => busy && !stopping && buyer.Equals(id) && IsWheel("Cycling");
    }
    // No strong global list of scene objects. Reused network ids on the next
    // stage do not refer to the same PurchaseInteraction object.
    static readonly ConditionalWeakTable<PurchaseInteraction,Box> boxes=new ConditionalWeakTable<PurchaseInteraction,Box>();
    static Box Identify(PurchaseInteraction p) {
        if(!Run.instance || !p || !NetworkServer.active) return null;
        string name=p.gameObject.name;
        if(name.EndsWith("(Clone)",StringComparison.Ordinal))name=name.Substring(0,name.Length-7);
        switch(name) {
            case "Chest1": case "Chest2": case "Chest1StealthedVariant": case "GoldChest":
            case "CategoryChestDamage": case "CategoryChestUtility": case "CategoryChestHealing":
            case "CategoryChest2Damage": case "CategoryChest2Utility": case "CategoryChest2Healing":
            case "CategoryChest2Damage Variant": case "CategoryChest2Utility Variant": case "CategoryChest2Healing Variant":
            case "EquipmentBarrel": case "Lockbox": case "LockboxVoid":
            case "LunarChest": case "VoidChest": case "VoidTriple": case "CasinoChest": break;
            default: return null;
        }
        if(RunArtifactManager.instance && DelusionChestController.isDelusionEnable)return null;
        var m=p.GetComponent<EntityStateMachine>();
        var c=p.GetComponent<ChestBehavior>();
        var o=p.GetComponent<OptionChestBehavior>();
        var r=p.GetComponent<RouletteChestController>();
        if(!m||(!c&&!o&&!r))return null;
        return new Box{machine=m,chest=c,option=o,roulette=r,count=c?c.dropCount:r?r.dropCount:0,payment=p.costType};
    }
    static NetworkUser Player(Interactor actor) {
        if(!actor)return null;
        var body=actor.GetComponent<CharacterBody>();
        var u=Util.LookUpBodyNetworkUser(body);
        if(!u && body && body.master && body.master.minionOwnership && body.master.minionOwnership.ownerMaster) {
            var owner=body.master.minionOwnership.ownerMaster.playerCharacterMasterController;
            if(owner)u=owner.networkUser;
        }
        return u && u.id.HasValidValue() ? u : null;
    }
    public static bool Allowed(PurchaseInteraction p, Interactor actor) {
        if(!NetworkServer.active || !boxes.TryGetValue(p,out var b))return true;
        var who=Player(actor);
        return who && (b.busy ? b.CanStop(who.id) : !b.spent.Contains(who.id));
    }
    // Called after the native early returns but BEFORE money, keys, free opens
    // or Sale Star stacks are consumed. The game's interaction loop is serial.
    public static bool Reserve(PurchaseInteraction p,Interactor actor) {
        if(!NetworkServer.active)return true;
        if(!boxes.TryGetValue(p,out var b)){
            b=Identify(p);
            if(b==null)return true;
            boxes.Add(p,b);
        }
        var who=Player(actor);
        if(!who || !p.available || p.lockGameObject || !b.machine)return false;
        if(b.busy) {
            // Roulette is a two-step purchase. Only its payer may stop the wheel.
            if(!b.CanStop(who.id) || p.costType!=CostTypeIndex.None)return false;
            b.stopping=true;
            return true;
        }
        if(b.roulette && !b.IsWheel("Idle"))return false;
        if(!b.spent.Add(who.id))return false;
        b.busy=true;
        b.buyer=who.id;
        b.stopping=false;
        p.StartCoroutine(Rearm(p,b));
        return true;
    }
    static bool ClosedByTeleporter(PurchaseInteraction p) =>
        p.setUnavailableOnTeleporterActivated && TeleporterInteraction.instance && !TeleporterInteraction.instance.isIdle;
    static IEnumerator Rearm(PurchaseInteraction p,Box b) {
        // Wait for the original state machine, not an estimated animation duration.
        var end=Time.time+50f;
        do {
            yield return new WaitForFixedUpdate();
            if(!p || !b.machine || !NetworkServer.active || !Run.instance || ClosedByTeleporter(p))yield break;
            if(Time.time>end){Debug.LogWarning("[PersonalChests] open timeout: "+p.name);yield break;}
        }while(!(b.machine.state is EntityStates.Barrel.Opened) && !b.IsWheel("Opened"));
        // A failed drop must never be recycled into another charge.
        if(b.chest && !b.chest.isChestOpened)yield break;
        bool remains=false;
        foreach(var u in NetworkUser.readOnlyInstancesList) {
            if(u && u.master && !b.spent.Contains(u.id)){remains=true;break;}
        }
        if(!remains)yield break;
        var identity=p.GetComponent<NetworkIdentity>();
        if(identity){
            b.hide=true;
            try{identity.RebuildObservers(false);}finally{b.hide=false;}
        }
        if(b.chest){
            b.chest.dropCount=b.count;
            b.chest.NetworkisChestOpened=false;
            b.chest.Roll();
            if(!b.chest.currentPickup.isValid)yield break;
        }else if(b.option)b.option.Roll();
        else if(b.roulette){
            b.roulette.dropCount=b.count;
            p.NetworkcostType=b.payment;
        }
        if(identity)identity.isPingable=true;
        if(b.roulette)b.machine.SetNextStateToMain();
        else b.machine.SetNextState(new EntityStates.Barrel.Closed());
        yield return new WaitForFixedUpdate();
        if(!p || !b.machine || !Run.instance || ClosedByTeleporter(p))yield break;
        b.busy=false;
        p.SetAvailable(true);
    }
    static bool MaySee(Box b,NetworkConnection conn){
        bool known=false;
        foreach(var u in NetworkUser.readOnlyInstancesList){
            if(!u||u.connectionToClient!=conn)continue;
            known=true;
            if(!b.spent.Contains(u.id))return true;
        }
        return !known;
    }
    public static bool OnCheckObserver(PurchaseInteraction p,NetworkConnection conn) =>
        !boxes.TryGetValue(p,out var b) || MaySee(b,conn);
    public static bool OnRebuildObservers(PurchaseInteraction p,HashSet<NetworkConnection> recipients,bool initial){
        if(initial||!boxes.TryGetValue(p,out var b)||!b.hide)return false;
        // Only remove existing observers. Use UNet's built-in hide message.
        foreach(var conn in p.GetComponent<NetworkIdentity>().observers)
            if(conn!=null && MaySee(b,conn)) recipients.Add(conn);
        return true;
    }
}
