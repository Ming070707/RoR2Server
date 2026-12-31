using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

if(args.Length!=4 || args[3] is not ("lab" or "release"))throw new ArgumentException("Managed directory, chest server directory, output, mode");
var (managed,baseline,root)=(args[0],args[1],args[2]);
string At(string folder,string filename)=>Path.Combine(root,folder,filename);
using var resolver=new DefaultAssemblyResolver();
foreach(var dir in new[]{managed,baseline,Path.Combine(root,"candidate"),Path.Combine(root,"control")})resolver.AddSearchDirectory(dir);
var opts=new ReaderParameters{AssemblyResolver=resolver,InMemory=true};
using var helper=AssemblyDefinition.ReadAssembly(At("candidate","PersonalEconomy.dll"),opts);
bool lab = args[3]=="lab";
using var assembly=AssemblyDefinition.ReadAssembly(Path.Combine(baseline,"RoR2.dll"),opts);
var mod=assembly.MainModule;
var originalRefs=mod.AssemblyReferences.Select(r=>r.FullName).OrderBy(x=>x).ToArray();
if(!mod.AssemblyReferences.Any(x=>x.Name=="PersonalChests") ||
   !mod.AssemblyReferences.Any(x=>x.Name=="LobbySurvivors") ||
   mod.GetType("ShareItemPatch.Patcher")!=null ||
   mod.AssemblyReferences.Any(x=>x.Name=="BenchClock" || x.Name=="PersonalEconomy"))throw new InvalidDataException("Wrong server");
MethodDefinition Method(string type,string name)=>mod.GetType("RoR2."+type).Methods.Single(m=>m.Name==name);
MethodReference Hook(string name)=>mod.ImportReference(helper.MainModule.GetType("PersonalEconomy").Methods.Single(m=>m.Name==name && m.IsPublic && m.IsStatic));
void MakeLab(ModuleDefinition module,string tag) {
    var body=module.GetType("RoR2.RoR2Application").Methods.Single(m=>m.Name=="Update").Body;
    using var clock=AssemblyDefinition.ReadAssembly(At("control","BenchClock.dll"),opts);
    var tick=module.ImportReference(clock.MainModule.GetType("BenchClock").Methods.Single(m=>m.Name=="Tick"));
    var il=body.GetILProcessor();
    il.InsertBefore(body.Instructions.First(),il.Create(OpCodes.Call,tick));
    // Count only actual drop creations (forwarding overloads converge here).
    var attrs=FieldAttributes.Public|FieldAttributes.Static;
    var counter=new FieldDefinition("TrialDroplets",attrs,module.TypeSystem.Int32);
    module.GetType("RoR2.RoR2Application").Fields.Add(counter);
    var create=module.GetType("RoR2.PickupDropletController").Methods.Single(m=>m.Name=="CreatePickupDroplet" && m.Parameters[0].ParameterType.Name=="CreatePickupInfo");
    var first=create.Body.Instructions.First();
    il=create.Body.GetILProcessor();
    il.InsertBefore(first,il.Create(OpCodes.Ldsfld,counter));
    il.InsertBefore(first,il.Create(OpCodes.Ldc_I4_1));
    il.InsertBefore(first,il.Create(OpCodes.Add));
    il.InsertBefore(first,il.Create(OpCodes.Stsfld,counter));
    module.Assembly.Write(At(tag,"RoR2.dll"));
}
if(lab) using(var ctrl=AssemblyDefinition.ReadAssembly(Path.Combine(baseline,"RoR2.dll"),opts))MakeLab(ctrl.MainModule,"control");
void Money(string type, string name, string hook, int offset) {
    var body=Method(type,name).Body;
    var call=body.Instructions.Single(i=>i.OpCode==OpCodes.Callvirt && i.Operand is MethodReference r &&
       r.FullName=="System.Void RoR2.TeamManager::GiveTeamMoney(RoR2.TeamIndex,System.UInt32,System.Boolean)");
    if(call.Offset!=offset)throw new InvalidDataException(name);
    var il=body.GetILProcessor();
    if(type=="DeathRewards") {
        // These are the effective attacker locals, after vanilla attribution overrides.
        if(body.Variables[2].VariableType.FullName!="RoR2.CharacterMaster" || body.Variables[0].VariableType.FullName!="RoR2.CharacterBody")
            throw new InvalidDataException("Attacker variables changed");
        il.InsertBefore(call,il.Create(OpCodes.Ldloc_2));
        il.InsertBefore(call,il.Create(OpCodes.Ldloc_0));
    }else il.InsertBefore(call,il.Create(OpCodes.Ldarg_1));
    call.OpCode=OpCodes.Call;
    call.Operand=Hook(hook);
    if(type=="MoneyPickup"){
        var first=body.Instructions.First();
        il.InsertBefore(first,il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(first,il.Create(OpCodes.Call,Hook("MayCollect")));
        il.InsertBefore(first,il.Create(OpCodes.Brtrue_S,first));
        il.InsertBefore(first,il.Create(OpCodes.Ret));
    }
}
Money("DeathRewards","OnKilledServer","Kill",0xb3);
Money("BarrelInteraction","OnInteractionBegin","Barrel",0x66);
Money("MoneyPickup","OnTriggerStay","Collect",0x4c);
{
    var body=Method("BossGroup","DropRewards").Body;
    var il=body.GetILProcessor();
    var count=body.Instructions.Single(i=>i.Operand is MethodReference r && r.Name=="get_participatingPlayerCount");
    var spawn=body.Instructions.Single(i=>i.Operand is MethodReference r && r.Name=="CreatePickupDroplet");
    var scale=body.Instructions.Single(i=>i.Operand is FieldReference r && r.Name=="scaleRewardsByPlayerCount");
    if(count.Offset!=0x2f || count.Next.OpCode!=OpCodes.Stloc_0 || spawn.Offset!=0x1cc ||
       spawn.Next.OpCode!=OpCodes.Ldloc_S || ((VariableDefinition)spawn.Next.Operand).Index!=8 ||
       body.Variables[8].VariableType.MetadataType!=MetadataType.Int32 || scale.Next.OpCode!=OpCodes.Brfalse_S)
        throw new InvalidDataException("Unexpected native reward loop");
    var players=new VariableDefinition(new ArrayType(mod.GetType("RoR2.CharacterMaster")));
    body.Variables.Add(players);
    count.OpCode=OpCodes.Call;
    count.Operand=Hook("Participants");
    var after=count.Next;
    il.InsertBefore(after,il.Create(OpCodes.Dup));
    il.InsertBefore(after,il.Create(OpCodes.Stloc,players));
    il.InsertBefore(after,il.Create(OpCodes.Ldlen));
    il.InsertBefore(after,il.Create(OpCodes.Conv_I4));
    // Even a non-scaling BossGroup owes each player one share of the reward.
    // The native bonus count, drop table and per-roll Boss chance remain intact.
    scale.Next.OpCode=OpCodes.Pop;
    scale.Next.Operand=null;
    il.InsertBefore(spawn,il.Create(OpCodes.Ldloc,players));
    il.InsertBefore(spawn,il.Create(OpCodes.Ldloc_S,body.Variables[8]));
    spawn.OpCode=OpCodes.Call;
    spawn.Operand=Hook("BossReward");
}
// An original MoneyPickup branch spans exactly 127 bytes. Do not keep old
// short-branch encodings across any of the newly inserted instructions.
var changed=new[]{Method("DeathRewards","OnKilledServer"),Method("BarrelInteraction","OnInteractionBegin"),
    Method("MoneyPickup","OnTriggerStay"),Method("BossGroup","DropRewards")};
foreach(var m in changed)m.Body.SimplifyMacros();
var file=At("candidate","RoR2.dll");
assembly.Write(file);
using(var result=AssemblyDefinition.ReadAssembly(file,opts)){
    var c=result.MainModule;
    foreach(var m in changed) {
        var body=c.GetType(m.DeclaringType.FullName).Methods.Single(x=>x.Name==m.Name).Body;
        foreach(var i in body.Instructions) {
            if(i.OpCode.OperandType==OperandType.ShortInlineBrTarget ||
               (i.OpCode.OperandType==OperandType.InlineBrTarget &&
                 (i.Operand is not Instruction target || !body.Instructions.Contains(target))))
                throw new InvalidDataException("Invalid branch in "+m.FullName);
        }
    }
    var hooks=c.Types.Where(t=>new[]{"MoneyPickup","BarrelInteraction","DeathRewards","BossGroup"}.Contains(t.Name))
        .SelectMany(t=>t.Methods).Where(m=>m.HasBody).SelectMany(m=>m.Body.Instructions)
        .Where(i=>i.Operand is MethodReference r && r.DeclaringType.FullName=="PersonalEconomy").Select(i=>((MethodReference)i.Operand).Name);
    if(!originalRefs.SequenceEqual(c.AssemblyReferences.Where(r=>r.Name!="PersonalEconomy").Select(r=>r.FullName).OrderBy(x=>x)) ||
       !hooks.OrderBy(x=>x).SequenceEqual(new[]{"Barrel","BossReward","Collect","Kill","MayCollect","Participants"}))
        throw new InvalidDataException("Candidate failed reference check: "+string.Join(",",hooks));
}
Console.WriteLine("Verified 3 personal money sources and direct BossGroup rewards. No test hooks in candidate.");
if(lab) MakeLab(mod,"personal");
