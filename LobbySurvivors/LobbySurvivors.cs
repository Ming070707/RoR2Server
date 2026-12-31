using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RoR2;
using RoR2.Networking;
using UnityEngine;
using UnityEngine.Networking;

// Server-only. The normal NetworkUser sync and the player's existing loadout
// are retained. Never grant an unlock, award an achievement, or edit a profile.
public static class LobbySurvivors
{
    static readonly Dictionary<string,string> Names = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
        {"COMMANDO","指挥官"}, {"HUNTRESS","女猎人"}, {"BANDIT2","潜行者"}, {"TOOLBOT","多功能枪兵"},
        {"ENGI","工程师"}, {"MAGE","工匠"}, {"MERC","雇佣兵"}, {"TREEBOT","雷克斯"},
        {"LOADER","装卸工"}, {"CROCO","呛鼻毒师"}, {"CAPTAIN","船长"}, {"RAILGUNNER","磁轨炮手"},
        {"VOIDSURVIVOR","虚空恶鬼"}, {"SEEKER","探寻者"}, {"FALSESON","虚假子嗣"}, {"CHEF","大厨"},
        {"DRONETECH","操作员"}, {"DRIFTER","漂泊者"}, {"ENFORCER2","执行者"}, {"ACOLYTE","侍僧"}
    };
    static string Key(SurvivorDef def) {
        string s=def.displayNameToken ?? "";
        return s.EndsWith("_BODY_NAME",StringComparison.Ordinal) ? s.Substring(0,s.Length-10) : s;
    }
    static string Title(SurvivorDef def) => Names.TryGetValue(Key(def),out var s) ? s : def.cachedName;
    static bool Lobby() => NetworkServer.active && !Run.instance && PreGameController.instance &&
                           PreGameController.instance.NetworkpregameStateInternal==0;
    static bool Available(NetworkUser who, SurvivorDef def) =>
        def && !def.hidden && def.bodyPrefab && def.CheckUserHasRequiredEntitlement(who) &&
        def.CheckRequiredExpansionEnabled(who);
    sealed class Throttle { public double next; }
    static readonly ConditionalWeakTable<NetworkUser,Throttle> Limits = new ConditionalWeakTable<NetworkUser,Throttle>();
    // Mirror the stock Chat packet, sending only to the requesting connection.
    static void Reply(NetworkUser who, string text) {
        if (!who || who.connectionToClient==null) return;
        var msg=new Chat.SimpleChatMessage {baseToken="<color=#ffcf74>[试玩]</color> "+text};
        var wr=new NetworkWriter();
        wr.StartMessage(59);
        wr.Write(msg.GetTypeIndex());
        wr.Write(msg);
        wr.FinishMessage();
        who.connectionToClient.SendWriter(wr,QosChannelIndex.chat.intVal);
    }
    public static void Welcome(NetworkUser who) {
        try {
            // The original connect announcement precedes AddPlayerForConnection.
            if (who && Lobby()) who.StartCoroutine(WelcomeWhenReady(who));
        } catch (Exception e) { Debug.LogWarning("[LobbySurvivors] hint: "+e.GetType().Name); }
    }
    static System.Collections.IEnumerator WelcomeWhenReady(NetworkUser who) {
        for (int i=0;i<10;i++) {
            yield return new WaitForSecondsRealtime(i==0?1f:.5f);
            if (!who || !Lobby()) yield break;
            if (who.authed && who.connectionToClient!=null && who.connectionToClient.isReady) break;
        }
        try {
            if (who.authed && who.connectionToClient!=null && who.connectionToClient.isReady)
                Reply(who,"准备前发 ！ 查看编号，发 ！15 或 !15 切换角色。仅本局有效，DLC 需本人拥有。");
        } catch (Exception e) { Debug.LogWarning("[LobbySurvivors] hint: "+e.GetType().Name); }
    }
    static string Parse(string input) {
        if(string.IsNullOrEmpty(input) || input.Length>72)return null;
        string s=input.Trim();
        if(s.Length==0 || (s[0]!='!' && s[0]!='！')) return null;
        s=s.Substring(1).Trim();
        if(s.Length==0 || s=="?" || s=="？")return s;
        // Only consume standalone numbers. Exclamations in regular chat pass through.
        if(char.IsDigit(s[0])) {
            var digits=s.ToCharArray();
            for(int i=0;i<digits.Length;i++) {
                if(digits[i]>='０' && digits[i]<='９') digits[i]=(char)('0'+digits[i]-'０');
                if(digits[i]<'0' || digits[i]>'9') return null;
            }
            return new string(digits);
        }
        foreach (string command in new[]{"角色","pick"}) {
            if(!s.StartsWith(command,StringComparison.OrdinalIgnoreCase))continue;
            string rest=s.Substring(command.Length);
            if(command=="pick" && rest.Length!=0 && !char.IsDigit(rest[0]) && !char.IsWhiteSpace(rest[0]))continue;
            return rest.Trim();
        }
        return null;
    }
    public static bool TrySay(ConCommandArgs args) {
        if(!NetworkServer.active || !args.sender || args.sender.connectionToClient==null ||
           args.userArgs==null || args.Count==0) return false;
        var who=args.sender;
        bool consumed=false;
        try {
            string choice=Parse(args.Count==1 ? args[0] : string.Join(" ",args.userArgs.ToArray()));
            if(choice==null) return false;
            consumed=true;
            if(!Lobby()) {Reply(who,"请在选人大厅准备前使用。");return true;}
            if(!who.authed || !who.connectionToClient.isReady) { Reply(who,"正在加入，请稍后重试。"); return true; }
            var throttle=Limits.GetValue(who, x=>new Throttle());
            double now=Time.realtimeSinceStartupAsDouble;
            if(now<throttle.next)return true;
            throttle.next=now+.3;
            var roster=new List<SurvivorDef>();
            foreach(var def in SurvivorCatalog.orderedSurvivorDefs) {
                if(def && !def.hidden && def.bodyPrefab && Names.ContainsKey(Key(def)))roster.Add(def);
            }
            if(choice.Length==0 || choice=="?" || choice=="？") {
                var options=new List<string>();
                for(int i=0;i<roster.Count;i++)
                    if(Available(who,roster[i])) options.Add((i+1)+" "+Title(roster[i]));
                Reply(who,"发 ！加编号 切换角色，例如 ！5 或 !5。仅列本人可用的角色。\n"+string.Join("  ",options.ToArray()));
                return true;
            }
            int pos;
            SurvivorDef selected=null;
            if(int.TryParse(choice,out pos)) {
                if(pos>0 && pos<=roster.Count) selected=roster[pos-1];
            } else {
                foreach(var def in roster) {
                    if(choice==Title(def) || choice.Equals(Key(def),StringComparison.OrdinalIgnoreCase) ||
                       choice.Equals(def.cachedName,StringComparison.OrdinalIgnoreCase)) { selected=def;break; }
                }
            }
            if(!selected) {Reply(who,"未找到该角色，请单独发 ！ 查看编号。");return true;}
            if(!Available(who,selected)) {Reply(who,"请确认本人拥有对应 DLC，并在大厅启用该扩展包。");return true;}
            var body=SurvivorCatalog.GetBodyIndexFromSurvivorIndex(selected.survivorIndex);
            if(body==BodyIndex.None || BodyCatalog.GetBodyPrefab(body)!=selected.bodyPrefab) {
                Reply(who,"角色暂不可用。");return true;
            }
            who.CmdSetBodyPreference(body);
            if(who.GetSurvivorPreference()!=selected) {Reply(who,"未能切换，稍后重试。");return true;}
            Reply(who,"已选 "+Title(selected)+"。直接点准备即可，头像仍可能显示锁定。");
            Debug.Log("[LobbySurvivors] selected "+Key(selected));
            return true;
        } catch(Exception e) {
            Debug.LogWarning("[LobbySurvivors] select: "+e.GetType().Name);
            return consumed;
        }
    }
}
