// SPDX-License-Identifier: GPL-2.0-or-later
using SidPlayFp.C64;

namespace Checks;

internal static class SchedulerChecks
{
    internal static void Run()
    {
        var clock = new EventScheduler();
        var trace = new List<int>();
        var cancelled = new ScheduledEvent(() => trace.Add(-1));
        var last = new ScheduledEvent(() => trace.Add(3));
        var first = new ScheduledEvent(() =>
        {
            trace.Add(1);
            clock.Schedule(last, 0);
            clock.Cancel(cancelled);
        });
        clock.Schedule(first, 1, Phase.Phi2);
        clock.Schedule(cancelled, 1, Phase.Phi2);
        clock.Schedule(new ScheduledEvent(() => trace.Add(2)), 1, Phase.Phi2);
        Check(clock.Remaining(first) == 3 && clock.IsPending(cancelled));
        Check(clock.Clock() == 1 && clock.Phase == Phase.Phi2);
        Check(clock.GetTime(Phase.Phi1) == 2 && clock.GetTime(Phase.Phi2) == 1);
        Check(!clock.IsPending(cancelled) && clock.Remaining(last) == 0);
        clock.Clock();
        clock.Clock();
        Check(trace.SequenceEqual([1, 2, 3]));
        clock.Schedule(new ScheduledEvent(() =>
        {
            Check(clock.Phase == Phase.Phi1 && clock.GetTime(Phase.Phi2) == 2);
            clock.SkipCpuLoops(3);
            Check(clock.GetTime(Phase.Phi1) == 8);
            Check(clock.ClockCpu() && !clock.ClockCpu());
        }), 0, Phase.Phi1);
        clock.Schedule(last, 8, Phase.Phi1);
        Check(clock.Clock(50) == 8 && clock.Remaining(last) == 2);
        clock.Reset();
        Check(!clock.IsPending(last) && clock.GetTime(Phase.Phi1) == 0);
        clock.Schedule(new ScheduledEvent(() => clock.SkipCpuLoops(4)), 0);
        Check(clock.Clock(10) == 9 && clock.GetTime(Phase.Phi1) == 8);
    }

    private static void Check(bool value)
    {
        if (!value) throw new InvalidOperationException("Unexpected scheduler state.");
    }
}
