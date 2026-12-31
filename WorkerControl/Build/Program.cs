using Mono.Cecil;
using Mono.Cecil.Cil;

static void TestPolicy()
{
    var policy = new WorkerPolicy(false);
    void Sample(int count, double dt, double simulation, int expected) {
        for(int i=0;i<count;i++) {
            int from=policy.Desired;
            var n=policy.Sample(dt,simulation);
            if (n<2 || n>4 || n-from>1) throw new Exception("Out of bounds");
        }
        if (policy.Desired!=expected) throw new Exception($"Expected {expected}, got {policy.Desired}");
    }
    Sample(400,.018,.018,2);
    Sample(1,1,.333,2);
    Sample(300,.019,.019,2);
    // Start on a window boundary. A single complete hot window is insufficient.
    policy.Reset();
    Sample(12,.125,.125,2);
    Sample(12,.125,.125,3);
    Sample(48,.125,.125,3);
    Sample(12,.25,.22,4);
    Sample(300,.15625,.15625,4);
    Sample(36,.125,.125,3);
    Sample(250,.02,.02,2);
    Sample(80,.25,.2,4);
    policy.Reset();
    Sample(1,4,0,2);
    Sample(200,.02,.02,2);
    policy=new WorkerPolicy();
    Sample(12,.25,.22,3);
    Sample(12,.25,.22,4);
    Sample(18,.25,.22,2);
    Sample(236,.25,.22,2);
    Sample(4,.25,.22,2);
    Sample(12,.25,.22,3);
    Sample(12,.25,.22,4);
    Sample(24,.1875,.1875,4);
    Sample(36,.125,.125,3);
    Sample(80,.0625,.0625,2);
    policy.Reset();
    Sample(24,.125,.125,3);
    Sample(36,.125,.125,2);
    Sample(1,1.7,0,2);
    Sample(12,.25,.22,3);
    Console.WriteLine("PASS: baseline, spike, 2-3-4 scaling, hysteresis, recovery, scene reset, benefit guard and cooldown");
}

TestPolicy();
if(args.Length == 0) return;
if(args.Length != 2) throw new ArgumentException("Expected prepared Managed and output directory.");
var managed=Path.GetFullPath(args[0]);
var output=Path.GetFullPath(args[1]);
var appPath=Path.Combine(managed,"RoR2.Server.dll");
using var resolver=new DefaultAssemblyResolver();
resolver.AddSearchDirectory(managed);
resolver.AddSearchDirectory(output);
var options=new ReaderParameters{ AssemblyResolver=resolver, InMemory=true };
using var app=AssemblyDefinition.ReadAssembly(appPath,options);
using var helper=AssemblyDefinition.ReadAssembly(Path.Combine(output,"WorkerControl.dll"),options);
var mod=app.MainModule;
var tick=helper.MainModule.GetType("AdaptiveWorkers").Methods.Single(m=>m.Name=="Tick" && m.IsStatic && m.IsPublic &&
    !m.HasParameters && m.ReturnType.FullName=="System.Void");
var update=mod.GetType("RoR2.RoR2Application").Methods.Single(m=>m.Name=="Update" && m.HasBody);
if(mod.Assembly.Name.Name!="RoR2" || mod.AssemblyReferences.Any(a=>a.Name=="WorkerControl" || a.Name=="BenchClock") ||
   !mod.GetType("RoR2.Console").Methods.Single(m=>m.Name=="RunConfigsAfterLoad").Body.Instructions.Any(i=>Equals(i.Operand,"exec server_startup")))
    throw new InvalidDataException("Expected a clean dedicated server assembly.");
var il=update.Body.GetILProcessor();
il.InsertBefore(update.Body.Instructions.First(),il.Create(OpCodes.Call,mod.ImportReference(tick)));
var dst=Path.Combine(output,"RoR2.Adaptive.dll");
app.Write(dst);
using var result=AssemblyDefinition.ReadAssembly(dst,options);
var first=result.MainModule.GetType("RoR2.RoR2Application").Methods.Single(m=>m.Name=="Update").Body.Instructions[0];
if (first.OpCode!=OpCodes.Call || first.Operand is not MethodReference entry ||
    entry.FullName!=tick.FullName || entry.DeclaringType.Scope.Name!="WorkerControl")
    throw new InvalidDataException("Unexpected Update hook");
Console.WriteLine("Verified server-only update hook.");
