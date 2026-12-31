using System;
using System.IO;
using System.Reflection;
using UnityEngine;

// The lab mounts /bench read-only. Its runtime copy is never used by the live server.
public static class BenchClock
{
    static readonly bool enabled = Environment.GetEnvironmentVariable("ROR2_LAB") == "local-only";
    static float next;
    static Action tick;
    static int revision;
    public static void Tick()
    {
        if (!enabled) return;
        try
        {
            if (Time.realtimeSinceStartup > next)
            {
                next = Time.realtimeSinceStartup + 1f;
                string dir = @"Z:\bench";
                string path = Path.Combine(dir, "Probe" + (revision + 1) + ".dll");
                if (File.Exists(path))
                {
                    ++revision;
                    var a = Assembly.Load(File.ReadAllBytes(path));
                    tick = (Action)Delegate.CreateDelegate(typeof(Action), a.GetType("Lab").GetMethod("Tick"));
                    Debug.Log("[LAB] loaded probe " + revision);
                }
            }
            if (tick != null) tick();
        }
        catch (Exception e)
        {
            tick = null;
            Debug.LogError("[LAB] halted " + e);
        }
    }
}
