using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Security.Cryptography;
if(args.Length!=4)throw new ArgumentException("managed, input DLL, output directory, variant");
var managed=Path.GetFullPath(args[0]);
var path=Path.GetFullPath(args[1]);
var dir=Path.GetFullPath(args[2]);
var variant=args[3];
if(variant is not ("fixed" or "adaptive" or "lab"))throw new ArgumentException("unknown variant");
using var resolver=new DefaultAssemblyResolver();
foreach(var folder in new[]{managed,Path.GetDirectoryName(path)!,dir})resolver.AddSearchDirectory(folder);
var opt=new ReaderParameters{AssemblyResolver=resolver,InMemory=true};
using var app=AssemblyDefinition.ReadAssembly(path,opt);
using var plugin=AssemblyDefinition.ReadAssembly(Path.Combine(dir,"LobbySurvivors.dll"),opt);
var mod=app.MainModule;
bool Has(string name)=>mod.AssemblyReferences.Any(x=>x.Name==name);
if(mod.Assembly.Name.Name!="RoR2" || Has("LobbySurvivors") || Has("BenchClock")!=(variant=="lab") ||
   Has("WorkerControl")!=(variant=="adaptive") ||
   !mod.GetType("RoR2.Console").Methods.Single(m=>m.Name=="RunConfigsAfterLoad").Body.Instructions.Any(i=>Equals(i.Operand,"exec server_startup")))
    throw new InvalidDataException("Expected correct dedicated server build.");
var chat=mod.GetType("RoR2.Chat");
var say=chat.Methods.Single(m=>m.Name=="CCSay" && m.IsStatic && m.Parameters.Single().ParameterType.FullName=="RoR2.ConCommandArgs");
var join=chat.Methods.Single(m=>m.Name=="SendPlayerConnectedMessage" && m.IsStatic && m.Parameters.Single().ParameterType.FullName=="RoR2.NetworkUser");
if(!chat.Methods.Any(m=>m.Name=="SendBroadcastChat" && m.Body.Instructions.Any(i=>i.OpCode==OpCodes.Ldc_I4_S && Convert.ToInt32(i.Operand)==59)))
    throw new InvalidDataException("Unknown chat format.");
void Insert(MethodDefinition target,string name,bool consume) {
    var helper=plugin.MainModule.GetType("LobbySurvivors").Methods.Single(m=>m.Name==name && m.IsPublic && m.IsStatic);
    if(helper.Parameters.Single().ParameterType.FullName!=target.Parameters.Single().ParameterType.FullName ||
       helper.ReturnType.FullName!=(consume?"System.Boolean":"System.Void"))throw new InvalidDataException("Hook signature");
    var il=target.Body.GetILProcessor();
    var original=target.Body.Instructions[0];
    il.InsertBefore(original,il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(original,il.Create(OpCodes.Call,mod.ImportReference(helper)));
    if(consume) {
        il.InsertBefore(original,il.Create(OpCodes.Brfalse,original));
        il.InsertBefore(original,il.Create(OpCodes.Ret));
    }
}
Insert(say,"TrySay",true);
Insert(join,"Welcome",false);
var file=Path.Combine(dir,variant+".dll");
app.Write(file);
using var check=AssemblyDefinition.ReadAssembly(file,opt);
foreach(string name in new[]{"CCSay","SendPlayerConnectedMessage"}) {
    var body=check.MainModule.GetType("RoR2.Chat").Methods.Single(m=>m.Name==name).Body.Instructions;
    if(body[1].OpCode!=OpCodes.Call || body[1].Operand is not MethodReference h || h.DeclaringType.Scope.Name!="LobbySurvivors")
        throw new InvalidDataException("Hook missing");
}
File.WriteAllText(Path.Combine(dir,variant+".sha256"),Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant());
Console.WriteLine($"Verified {variant} chat integration.");
