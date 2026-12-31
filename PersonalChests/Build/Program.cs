using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 4) throw new ArgumentException("managed baseDir outputDir labDir");
var (managed, baseDir, output, lab) = (args[0],args[1],args[2],args[3]);
using var resolver=new DefaultAssemblyResolver();
foreach(string folder in args)resolver.AddSearchDirectory(folder);
var reader=new ReaderParameters{AssemblyResolver=resolver, InMemory=true};
using var assembly=AssemblyDefinition.ReadAssembly(Path.Combine(baseDir,"fixed.dll"),reader);
using var helper=AssemblyDefinition.ReadAssembly(Path.Combine(output,"PersonalChests.dll"),reader);
var mod=assembly.MainModule;
var existing=mod.AssemblyReferences.Select(x=>x.FullName)
    .Union(helper.MainModule.AssemblyReferences.Where(x=>x.Name=="System.Core").Select(x=>x.FullName)).OrderBy(x=>x).ToArray();
var handler=helper.MainModule.GetType("PersonalChests");
var purchase=mod.GetType("RoR2.PurchaseInteraction");
if(mod.GetType("ShareItemPatch.Patcher")!=null ||
   mod.AssemblyReferences.Any(a=>a.Name=="BenchClock" || a.Name=="PersonalChests") ||
   !mod.AssemblyReferences.Any(a=>a.Name=="LobbySurvivors"))
    throw new InvalidDataException("Expected the unshared lobby server build.");
MethodDefinition Signature(string name)=>handler.Methods.Single(m=>m.Name==name && m.IsStatic && m.IsPublic);
void Guard(string name,string hook,int offset,bool needsResult){
    var m=purchase.Methods.Single(x=>x.Name==name);
    var h=Signature(hook);
    if(m.Parameters.Single().ParameterType.FullName!="RoR2.Interactor" || h.Parameters.Count!=2 ||
        h.Parameters[0].ParameterType.FullName!=purchase.FullName ||
        h.Parameters[1].ParameterType.FullName!="RoR2.Interactor" ||
        h.ReturnType.MetadataType!=MetadataType.Boolean)throw new InvalidDataException(h.FullName);
    var start=m.Body.Instructions.Single(i=>i.Offset==offset);
    if(offset!=0 && (start.OpCode!=OpCodes.Ldarg_1 || start.Previous.OpCode!=OpCodes.Blt_S ||
       m.Body.Instructions.Any(i=>i.Operand==start))) throw new InvalidDataException("Unexpected purchase gate.");
    var il=m.Body.GetILProcessor();
    il.InsertBefore(start,il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(start,il.Create(OpCodes.Ldarg_1));
    il.InsertBefore(start,il.Create(OpCodes.Call,mod.ImportReference(h)));
    il.InsertBefore(start,il.Create(OpCodes.Brtrue_S,start));
    if(needsResult)il.InsertBefore(start,il.Create(OpCodes.Ldc_I4_0));
    il.InsertBefore(start,il.Create(OpCodes.Ret));
}
Guard("GetInteractability","Allowed",0,true);
// All early exits for insufficient funds and interaction conditions precede this point.
Guard("OnInteractionBegin","Reserve",0x34,false);
void Override(string name){
    var basis=purchase.BaseType.Resolve().Methods.Single(m=>m.Name==name && m.IsVirtual);
    var hook=Signature(name);
    if(purchase.Methods.Any(m=>m.Name==name) ||
       !basis.Parameters.Select(p=>p.ParameterType.FullName).SequenceEqual(hook.Parameters.Skip(1).Select(p=>p.ParameterType.FullName)) ||
       hook.ReturnType.MetadataType!=MetadataType.Boolean)throw new InvalidDataException(name);
    var method=new MethodDefinition(name,MethodAttributes.Public|MethodAttributes.Virtual|MethodAttributes.HideBySig,mod.TypeSystem.Boolean);
    foreach(var p in basis.Parameters)method.Parameters.Add(new ParameterDefinition(p.Name,p.Attributes,mod.ImportReference(p.ParameterType)));
    purchase.Methods.Add(method);
    var il=method.Body.GetILProcessor();
    il.Emit(OpCodes.Ldarg_0);
    foreach(var param in method.Parameters)il.Emit(OpCodes.Ldarg,param);
    il.Emit(OpCodes.Call,mod.ImportReference(hook));
    il.Emit(OpCodes.Ret);
}
Override("OnCheckObserver");
Override("OnRebuildObservers");
var file=Path.Combine(output,"RoR2.dll");
assembly.Write(file);
using(var candidate=AssemblyDefinition.ReadAssembly(file,reader)){
    var c=candidate.MainModule;
    if(!c.AssemblyReferences.Where(x=>x.Name!="PersonalChests").Select(x=>x.FullName).OrderBy(x=>x).SequenceEqual(existing) ||
       c.AssemblyReferences.Count(x=>x.Name=="PersonalChests")!=1 ||
       c.GetType("RoR2.PurchaseInteraction").Methods.SelectMany(m=>m.HasBody?m.Body.Instructions.AsEnumerable():Enumerable.Empty<Instruction>())
           .Count(i=>i.Operand is MethodReference r && r.DeclaringType.FullName=="PersonalChests")!=4)
           throw new InvalidDataException("Candidate verification failed");
}
Console.WriteLine("Verified non-sharing server with four chest hooks, no lab code.");
if(lab=="-") return;
using var clock=AssemblyDefinition.ReadAssembly(Path.Combine(lab,"BenchClock.dll"),reader);
var update=mod.GetType("RoR2.RoR2Application").Methods.Single(x=>x.Name=="Update").Body;
var patch=update.GetILProcessor();
var tick=clock.MainModule.GetType("BenchClock").Methods.Single(m=>m.Name=="Tick");
patch.InsertBefore(update.Instructions.First(),patch.Create(OpCodes.Call,mod.ImportReference(tick)));
assembly.Write(Path.Combine(lab,"RoR2.dll"));
