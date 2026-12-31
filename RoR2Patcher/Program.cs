// Dedicated server port for Steam 27247517, derived from albodin/coreep's
// RoR2Server (GPL-3.0). Only modify a separate, server-only copy.
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace RoR2DedicatedPatcher;

static class Program
{
    static int Main(string[] args)
    {
        try
        {
            if (args.Length != 2 || (args[0] != "--check" && args[0] != "--verify" && args[0] != "--patch"))
                throw new ArgumentException("Usage: RoR2Patcher --check|--verify|--patch <path to original RoR2.dll>");
            string input = Path.GetFullPath(args[1]);
            string dir = Path.GetDirectoryName(input)!;
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(dir);
            var read = new ReaderParameters { AssemblyResolver = resolver, InMemory = true };
            using var assembly = AssemblyDefinition.ReadAssembly(input, read);
            if (args[0] == "--verify")
            {
                Inspect(assembly.MainModule, true);
                Console.WriteLine("Server assembly verified.");
                return 0;
            }

            Inspect(assembly.MainModule, false);
            if (args[0] == "--check")
            {
                Console.WriteLine("All required patterns match. No files written.");
                return 0;
            }

            // Cannot overwrite the original, including when run directly in a Steam library.
            string output = Path.Combine(dir, "RoR2.Server.dll");
            string temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                assembly.Write(temp);
                using (var written = AssemblyDefinition.ReadAssembly(temp, read))
                    Inspect(written.MainModule, true);
                File.Move(temp, output, true);
            }
            finally { File.Delete(temp); }
            Console.WriteLine($"Verified output: {output}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: " + ex.Message);
            return 1;
        }
    }

    static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidDataException("Incompatible assembly or already patched: " + name);
    }

    static MethodDefinition Method(TypeDefinition? type, string name)
    {
        var methods = type?.Methods.Where(m => m.Name == name && m.HasBody).ToArray();
        if (methods?.Length != 1) throw new InvalidDataException($"Expected one {type?.FullName}::{name}");
        return methods[0];
    }

    static bool Ref(Instruction? i, string type, string name) =>
        i?.Operand is MemberReference m && m.DeclaringType?.FullName == type && m.Name == name;

    static Instruction Unique(MethodDefinition method, Func<Instruction, bool> match, string name)
    {
        var all = method.Body.Instructions.Where(match).ToArray();
        Require(all.Length == 1, $"{method.FullName}: {name}, found {all.Length}");
        return all[0];
    }

    static int Phase(MethodDefinition m)
    {
        var attr = m.CustomAttributes.Single(a => a.AttributeType.FullName == "RoR2.InitDuringStartupPhaseAttribute");
        return Convert.ToInt32(attr.ConstructorArguments[0].Value);
    }

    // In check mode edits live only in memory. Verify mode checks the emitted code without modifying it.
    static void Inspect(ModuleDefinition mod, bool verify)
    {
        Require(mod.Assembly.Name.Name == "RoR2", "expected stock RoR2.dll");
        const string appName = "RoR2.RoR2Application";
        var app = mod.GetType(appName);
        // Steam dedicated hosts set maxConnections from the requested player count,
        // then pass a separate literal 4 to the native UNet listener. Use the same
        // configured limit for both. Do not modify the client/listen-host branch.
        const string manager = "UnityEngine.Networking.NetworkManager";
        var ensure = Method(mod.GetType("RoR2.Networking.NetworkManagerSystemSteam"), "EnsureDesiredHost");
        var listen = Unique(ensure, i => Ref(i, manager, "StartServer") &&
            i.Operand is MethodReference mr && mr.Parameters.Count == 2 &&
            mr.Parameters[1].ParameterType.FullName == "System.Int32", "dedicated UNet topology");
        var limit = Unique(ensure, i => Ref(i, manager, "set_maxConnections") &&
            Ref(i.Previous, "RoR2.Networking.HostDescription/HostingParameters", "maxPlayers"),
            "configured Steam player limit");
        Require(limit.Offset < listen.Offset, "player limit order");
        if (!verify)
        {
            Require(listen.Previous.OpCode == OpCodes.Ldc_I4_4 &&
                Ref(listen.Previous.Previous, manager, "get_connectionConfig"), "stock listener size");
            var getConfig = (MethodReference)listen.Previous.Previous.Operand;
            var getMax = getConfig.DeclaringType.Resolve().Methods.Single(m =>
                m.Name == "get_maxConnections" && m.Parameters.Count == 0 && m.ReturnType.FullName == "System.Int32");
            listen.Previous.OpCode = OpCodes.Ldarg_0;
            ensure.Body.GetILProcessor().InsertBefore(listen, Instruction.Create(OpCodes.Call, mod.ImportReference(getMax)));
        }
        else
        {
            Require(Ref(listen.Previous, manager, "get_maxConnections") &&
                listen.Previous.Previous.OpCode == OpCodes.Ldarg_0 &&
                Ref(listen.Previous.Previous.Previous, manager, "get_connectionConfig"), "listener size");
        }
        var ctor = Method(mod.GetType("RoR2.SteamworksServerManager"), ".ctor");
        var dedicated = Unique(ctor, i => i.OpCode == OpCodes.Callvirt &&
            Ref(i, "Facepunch.Steamworks.Server", "set_DedicatedServer"), "server flag");
        Require(dedicated.Previous.OpCode == (verify ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0), "server flag value");
        if (!verify) dedicated.Previous.OpCode = OpCodes.Ldc_I4_1;

        // The stock server library expects the game's own App ID. Leave it and all
        // authentication checks intact. Unity supplies the version from the installed game.
        Unique(ctor, i => i.OpCode == OpCodes.Ldc_I4 && Equals(i.Operand, 632360) &&
            Ref(i.Next?.Next, "Facepunch.Steamworks.Server", ".ctor"), "server AppID");
        Unique(Method(app, "AssignBuildId"), i => Ref(i, "UnityEngine.Application", "get_version") &&
            Ref(i.Next, appName, "buildId"), "Unity build version");
        Unique(ctor, i => Ref(i, appName, "GetBuildId") &&
            Ref(i.Next, "Facepunch.Steamworks.ServerInit", "VersionString"), "Steam version");
        var auth = Method(mod.GetType("RoR2.Networking.ServerAuthManager"), "HandleSetClientAuth");
        Unique(auth, i => Ref(i, appName, "GetBuildId"), "network version");
        foreach (var reason in new[] {"KICK_REASON_BADVERSION", "KICK_REASON_BADPASSWORD"})
            Require(auth.Body.Instructions.Any(i => Equals(i.Operand, reason)), reason);

        // CollectHandlers is already registered for an earlier initialization phase.
        // Reuse the static Console.get_instance/SubmitCmd call, with no duplicate host command.
        var startup = Method(mod.GetType("RoR2.Console"), "RunConfigsAfterLoad");
        var handlers = Method(mod.GetType("RoR2.Networking.NetworkMessageHandlerAttribute"), "CollectHandlers");
        Require(Phase(handlers) < Phase(startup), "network initialization order");
        var config = Unique(startup, i => i.OpCode == OpCodes.Ldstr &&
            Equals(i.Operand, verify ? "exec server_startup" : "exec autoexec") &&
            Ref(i.Previous?.Previous, "RoR2.Console", "get_instance") &&
            Ref(i.Next?.Next, "RoR2.Console", "SubmitCmd"), "startup command");
        if (!verify) config.Operand = "exec server_startup";

        // A headless host needs Steam GameServer, not a logged-in player or a lobby.
        // Initialize Facepunch's platform conventions without constructing a player client.
        var move = Method(app.NestedTypes.Single(t => t.Name.StartsWith("<InitializeGameRoutine>d__")), "MoveNext");
        var platform = Unique(Method(mod.GetType("RoR2.SteamworksClientManager"), ".ctor"),
            i => Ref(i, "Facepunch.Steamworks.Config", "ForUnity"), "platform setup");
        if (!verify)
        {
            var load = Unique(move, i => i.OpCode == OpCodes.Ldsfld &&
                Ref(i, appName, "loadSteamworksClient"), "player startup");
            var failed = Unique(move, i => i.OpCode == OpCodes.Stfld &&
                Ref(i, appName, "steamworksFailed"), "startup boundary");
            Require(load.Offset < failed.Offset && failed.Offset - load.Offset < 64 &&
                failed.Previous.Previous.Previous.Operand == failed.Next, "player startup control flow");
            // Preserve instruction identities so existing branch targets remain valid.
            load.OpCode = OpCodes.Ldstr;
            load.Operand = "WindowsPlayer";
            load.Next.OpCode = OpCodes.Call;
            load.Next.Operand = platform.Operand;
            for (var i = load.Next.Next; i != failed.Next; i = i.Next)
            {
                i.OpCode = OpCodes.Nop;
                i.Operand = null;
            }
        }
        else
        {
            Unique(move, i => Ref(i, "Facepunch.Steamworks.Config", "ForUnity") &&
                Equals(i.Previous.Operand, "WindowsPlayer"), "headless platform setup");
            Require(!move.Body.Instructions.Any(i => Ref(i, appName, "loadSteamworksClient")), "player startup");
        }
    }
}
