using System;
using System.Collections;
using System.Collections.Generic;
using RoR2;
using UnityEngine;
using UnityEngine.Networking;

public static class PersonalEconomy
{
    static CharacterMaster PlayerOwner(CharacterMaster source) {
        // Defensive bound for corrupt/cyclic ownership links. No scan of other
        // players and no "nearest player" guess on an unowned kill.
        for(int i=0; source && i<16; ++i) {
            if(source.playerCharacterMasterController) return source;
            var link=source.minionOwnership;
            if(!link)break;
            source=link.ownerMaster;
        }
        return null;
    }
    static CharacterMaster Master(Component component) {
        if(!component)return null;
        var body=component.GetComponentInParent<CharacterBody>();
        return body ? body.master : null;
    }
    static void Award(TeamManager manager, TeamIndex team, uint coins, bool bypass, CharacterMaster source) {
        if(!NetworkServer.active)return;
        if(team!=TeamIndex.Player) {
            manager.GiveTeamMoney(team,coins,bypass);
            return;
        }
        var owner=PlayerOwner(source);
        if(owner)owner.GiveMoney(coins,bypass);
    }
    public static void Kill(TeamManager manager, TeamIndex team, uint coins, bool bypass, CharacterMaster responsible, CharacterBody body) =>
        Award(manager,team,coins,bypass,responsible?responsible:Master(body));
    public static void Barrel(TeamManager manager, TeamIndex team, uint coins, bool bypass, Interactor opener) =>
        Award(manager,team,coins,bypass,Master(opener));
    public static void Collect(TeamManager manager, TeamIndex team, uint coins, bool bypass, Collider collector) =>
        Award(manager,team,coins,bypass,Master(collector));
    public static bool MayCollect(Collider collector) {
        if(!NetworkServer.active || !collector)return false;
        if(TeamComponent.GetObjectTeam(collector.gameObject)!=TeamIndex.Player)return true;
        return PlayerOwner(Master(collector));
    }
    // Capture once per BossGroup.DropRewards invocation. Bodies are transient;
    // dead players keep their CharacterMaster and inventory across stages.
    public static CharacterMaster[] Participants(Run run) {
        var party=new List<CharacterMaster>();
        if(NetworkServer.active && run) {
            foreach(var player in PlayerCharacterMasterController.instances) {
                var master=player ? player.master : null;
                if(master && master.inventory && !party.Contains(master))party.Add(master);
            }
        }
        return party.ToArray();
    }
    public static void BossReward(UniquePickup pickup, Vector3 position, Vector3 velocity, CharacterMaster[] party, int index) {
        if(!NetworkServer.active || party.Length==0)return;
        var owner=party[index%party.Length];
        if(!owner || !owner.inventory || !pickup.isValid)return;
        var def=PickupCatalog.GetPickupDef(pickup.pickupIndex);
        if(def==null)return;
        var inv=owner.inventory;
        if(def.itemIndex!=ItemIndex.None) {
            if(pickup.isRental)inv.GiveItemRented(def.itemIndex,1);
            else if(pickup.isTempItem)inv.GiveItemTemp(def.itemIndex,pickup.decayValue);
            else inv.GiveItemPermanent(def.itemIndex,1);
            GenericPickupController.SendPickupMessage(owner,pickup,1);
            return;
        }
        // A non-item from a special drop table must not become public loot.
        // Use the original grant delegate with a body. Never discard a held Q item.
        if(Run.instance)Run.instance.StartCoroutine(GrantSpecial(owner,def,pickup));
    }
    static IEnumerator GrantSpecial(CharacterMaster owner,PickupDef def,UniquePickup pickup) {
        while(owner && Run.instance && owner.inventory) {
            var body=owner.GetBody();
            if(body && body.healthComponent && body.healthComponent.alive &&
              (def.equipmentIndex==EquipmentIndex.None || owner.inventory.GetEquipmentIndex()==EquipmentIndex.None)) {
                if(def.attemptGrant==null) {
                    Debug.LogWarning("[PersonalEconomy] No grant handler for "+def.internalName);
                    yield break;
                }
                var context=new PickupDef.GrantContext{body=body,uniquePickup=pickup,position=body.corePosition,rotation=Quaternion.identity};
                def.attemptGrant(ref context);
                if(context.shouldNotify) GenericPickupController.SendPickupMessage(owner,pickup,1);
                yield break;
            }
            yield return new WaitForSeconds(1f);
        }
    }
}
