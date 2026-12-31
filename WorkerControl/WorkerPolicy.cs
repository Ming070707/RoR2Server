using System;

// One instance per server. Samples are non-overlapping, measured in wall time.
public sealed class WorkerPolicy
{
    public int Desired { get; private set; } = 2;
    int trend, consecutive, frames;
    double wall, simulated;
    readonly bool guard;
    int observed;
    double baseMs, baseSpeed, trialMs, trialSpeed, cooldown;
    public WorkerPolicy(bool checkBenefit=true) {guard=checkBenefit;}

    public void Reset()
    {
        Desired = 2;
        trend = consecutive = frames = 0;
        wall = simulated = 0;
        observed=0;
        baseMs=baseSpeed=trialMs=trialSpeed=cooldown=0;
    }

    public int Sample(double dt, double fixedSeconds)
    {
        if (!(dt > 0 && dt <= 1.5 && fixedSeconds >= 0 && fixedSeconds <= 2))
        {
            // Loading pause, clock reset or suspended VM. Do not treat as sustained load.
            Reset();
            return Desired;
        }
        if (cooldown>0) { cooldown-=dt;return Desired; }
        frames++;
        wall += dt;
        simulated += fixedSeconds;
        if (wall < 1.5) return Desired;
        double ms = 1000 * wall / frames;
        double speed = simulated / wall;
        wall = simulated = frames = 0;
        int direction = 0;
        if (Desired == 2 && (ms >= 85 || (ms >= 45 && speed < .965))) direction = 1;
        else if (Desired == 3 && (ms >= 175 || (ms >= 85 && speed < .925))) direction = 1;
        else if (Desired == 4 && ms <= 130 && speed >= .96) direction = -1;
        else if (Desired == 3 && ms <= 68 && speed >= .98) direction = -1;

        // A longer frame can also be a symptom of scheduling overhead.
        // Keep the higher count only if it pays for itself on this host.
        if (guard && Desired>2 && direction<=0 && baseMs>0)
        {
            trialMs+=ms;
            trialSpeed+=speed;
            if (++observed>=3)
            {
                double average=trialMs/observed, progress=trialSpeed/observed;
                bool improved=(average<=.95*baseMs && progress>=baseSpeed-.01) ||
                              (progress>=baseSpeed+.025 && average<=1.02*baseMs);
                if (!improved)
                {
                    Reset();
                    cooldown=60;
                    return Desired;
                }
                trialMs=trialSpeed=observed=0;
            }
        }
        consecutive = direction == 0 ? 0 : direction == trend ? consecutive + 1 : 1;
        trend = direction;
        if (consecutive >= (direction > 0 ? 2 : 3))
        {
            if(Desired==2) { baseMs=ms; baseSpeed=speed; }
            Desired += direction;
            trialMs=trialSpeed=observed=0;
            consecutive = trend = 0;
        }
        return Desired;
    }
}
