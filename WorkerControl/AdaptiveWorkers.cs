using System;
using UnityEngine;
using Unity.Jobs.LowLevel.Unsafe;
using RoR2;

// Called on the Unity main thread only. Leave fixed timestep, frame target,
// networking and thread affinity untouched.
public static class AdaptiveWorkers
{
#if ADAPTIVE && !GUARDED
    static readonly WorkerPolicy Policy = new WorkerPolicy(false);
#else
    static readonly WorkerPolicy Policy = new WorkerPolicy();
#endif
    static Stage scene;
    static double last, fixedAt;
    static int limit;
    static bool disabled;
    public static void Tick() { UpdatePolicy(true); }

    public static void UpdatePolicy(bool enabled)
    {
        if (disabled) return;
        try
        {
            if (limit == 0)
            {
                limit = Math.Min(4, JobsUtility.JobWorkerMaximumCount);
                Debug.Log($"[WORKERS] initial={JobsUtility.JobWorkerCount} max={JobsUtility.JobWorkerMaximumCount} limit={limit}");
                if (limit < 2) { disabled=true; return; }
            }
            var stage=Stage.instance;
            double now=Time.realtimeSinceStartupAsDouble, clock=Time.fixedTimeAsDouble;
            if (!enabled || !stage || !Run.instance || !ReferenceEquals(stage,scene) ||
                Time.timeScale <= 0 || last <= 0)
                Policy.Reset();
            else
                Policy.Sample(now-last,clock-fixedAt);
            scene=stage;
            last=now;
            fixedAt=clock;
            int next=Math.Min(limit,Policy.Desired);
            int before=JobsUtility.JobWorkerCount;
            if (before == next) return;
            JobsUtility.JobWorkerCount=next;
            if (JobsUtility.JobWorkerCount!=next) throw new InvalidOperationException("worker count did not change");
            Debug.Log($"[WORKERS] from={before} to={next} at={now:F2}");
        }
        catch (Exception ex)
        {
            disabled=true;
            try { if (limit>=2) JobsUtility.JobWorkerCount=2; } catch (Exception) {}
            Debug.LogError("[WORKERS] disabled: "+ex);
        }
    }
}
