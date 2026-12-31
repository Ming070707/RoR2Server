using Mono.Cecil;
using Mono.Cecil.Cil;
if (args.Length != 2) throw new ArgumentException("Expected managed directory and test output directory.");
string target = Path.GetFullPath(args[1]);
using var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(args[0]);
resolver.AddSearchDirectory(target);
var options = new ReaderParameters { AssemblyResolver = resolver, InMemory = true };
using var app = AssemblyDefinition.ReadAssembly(Path.Combine(args[0], "RoR2.Server.dll"), options);
using var probe = AssemblyDefinition.ReadAssembly(Path.Combine(target, "BenchClock.dll"), options);
var mod = app.MainModule;
if (mod.AssemblyReferences.Any(r => r.Name == "BenchClock") || !mod.GetType("RoR2.Console").Methods
    .Single(m => m.Name == "RunConfigsAfterLoad").Body.Instructions.Any(i => Equals(i.Operand, "exec server_startup")))
    throw new InvalidDataException("Expected a clean server copy.");
var tick = mod.ImportReference(probe.MainModule.GetType("BenchClock").Methods.Single(m => m.Name == "Tick"));
var update = mod.GetType("RoR2.RoR2Application").Methods.Single(m => m.Name == "Update");
var il = update.Body.GetILProcessor();
il.InsertBefore(update.Body.Instructions.First(), il.Create(OpCodes.Call, tick));
app.Write(Path.Combine(target, "RoR2.Bench.dll"));
