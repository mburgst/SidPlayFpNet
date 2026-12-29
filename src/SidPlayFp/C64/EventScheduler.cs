// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 Event, EventCallback and EventScheduler, 2026-12-29.
// Copyright 2001 Simon White, 2009 Antti S. Lankila, 2011-2015 Leandro Nini.

namespace SidPlayFp.C64;

internal enum Phase { Phi1, Phi2 }

internal class ScheduledEvent(Action? callback = null)
{
    internal ScheduledEvent? Next;
    internal long TriggerTime;
    internal bool Pending;
    public virtual void Execute() => callback!();
}

/// <summary>Half-cycle clock. Intrusive FIFO ordering also applies to newly scheduled events
/// at the current instant. One instance belongs to one C64.</summary>
public sealed class EventScheduler
{
    internal EventScheduler() { }
    /// <summary>Current full-cycle timestamps for an attached SID backend.</summary>
    public long Phi1 => GetTime(Phase.Phi1);
    public long Phi2 => GetTime(Phase.Phi2);

    private ScheduledEvent? first;
    private long time;
    private int limit, count;

    internal Phase Phase => (Phase)(time & 1);
    internal long GetTime(Phase phase) => (time + ((int)phase ^ 1)) >> 1;
    internal bool IsPending(ScheduledEvent item) => item.Pending;
    internal long Remaining(ScheduledEvent item) => item.TriggerTime - time;

    internal void Schedule(ScheduledEvent item, long cycles, Phase phase) =>
        Insert(item, time + ((time & 1) ^ (int)phase) + 2 * cycles);

    internal void Schedule(ScheduledEvent item, long cycles) => Insert(item, time + 2 * cycles);

    private void Insert(ScheduledEvent item, long when)
    {
        if (item.Pending)
            throw new InvalidOperationException("Event is already scheduled.");
        ref ScheduledEvent? link = ref first;
        while (link is { } current && current.TriggerTime <= when)
            link = ref current.Next;
        item.TriggerTime = when;
        item.Pending = true;
        item.Next = link;
        link = item;
    }

    internal void Cancel(ScheduledEvent item)
    {
        if (!item.Pending) return;
        ref ScheduledEvent? link = ref first;
        while (link is { } current)
        {
            if (current == item)
            {
                link = current.Next;
                current.Next = null;
                current.Pending = false;
                return;
            }
            link = ref current.Next;
        }
    }

    internal void Reset()
    {
        while (first != null) Cancel(first);
        time = 0;
        limit = count = 0;
    }

    internal int Clock(int budget = 1)
    {
        ScheduledEvent item = first ?? throw new InvalidOperationException("Empty scheduler.");
        first = item.Next;
        item.Next = null;
        item.Pending = false;
        time = item.TriggerTime;
        limit = budget;
        count = 1;
        item.Execute();
        return count;
    }

    // CPU events may be batched until the next peripheral event, never across a tie.
    internal bool ClockCpu()
    {
        if (count >= limit || (first != null && first.TriggerTime <= time + 2)) return false;
        time += 2;
        count++;
        return true;
    }

    internal void SkipCpuLoops(int cycles)
    {
        int available = limit - count;
        if (first != null)
        {
            long gap = first.TriggerTime - time;
            if (gap <= 0) return;
            available = (int)Math.Min(available, (gap - 1) / 2);
        }
        int skip = available / cycles * cycles;
        time += 2L * skip;
        count += skip;
    }
}
