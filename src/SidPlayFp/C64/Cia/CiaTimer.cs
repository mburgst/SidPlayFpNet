// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2013 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2009-2014 VICE Project
// Copyright 2007-2010 Antti Lankila
// Copyright 2000 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0 src/c64/CIA/timer.h, timer.cpp
// and the Timer B cascade logic in mos652x.h.

namespace SidPlayFp.C64;

/// <summary>One CIA timer, including the two-stage count and load pipelines.</summary>
internal sealed class CiaTimer
{
    private const int Start = 0x01, Step = 0x04, OneShot = 0x08, ForceLoad = 0x10, Phi2In = 0x20;
    private const int ControlMask = Start | OneShot | ForceLoad | Phi2In;
    private const int Count2 = 0x100, Count3 = 0x200;
    private const int OneShot0 = OneShot << 8, OneShot1 = OneShot << 16;
    private const int Load1 = ForceLoad << 8, Load = ForceLoad << 16;
    private const int Output = int.MinValue;

    private readonly EventScheduler scheduler;
    private readonly Action underflow;
    private readonly ScheduledEvent tick, skip;
    // -1 stopped, 0 ticking, positive = first skipped Phi1 cycle.
    private long pauseTime;
    private int state;
    private byte lastControl;
    private ushort latch;
    private bool pbToggle;

    internal ushort Value { get; private set; }
    internal bool Started => (state & Start) != 0;
    internal bool PortBit(byte control) => (control & 4) != 0 ? pbToggle : (state & Output) != 0;

    internal CiaTimer(EventScheduler scheduler, Action underflow)
    {
        this.scheduler = scheduler;
        this.underflow = underflow;
        tick = new ScheduledEvent(Tick);
        skip = new ScheduledEvent(Skip);
    }

    internal void Reset()
    {
        scheduler.Cancel(tick);
        scheduler.Cancel(skip);
        Value = latch = 0xffff;
        pbToggle = false;
        state = lastControl = 0;
        pauseTime = 0;
        scheduler.Schedule(tick, 1, Phase.Phi1);
    }

    internal void LatchLo(byte data)
    {
        latch = (ushort)((latch & 0xff00) | data);
        if ((state & Load) != 0)
            Value = latch;
    }

    internal void LatchHi(byte data)
    {
        latch = (ushort)((latch & 0xff) | (data << 8));
        if ((state & Load) != 0)
            Value = latch;
        else if (!Started)
            state |= Load1;
    }

    internal void SetControl(byte data, bool risingStart)
    {
        if (risingStart)
            pbToggle = true;
        state = (state & ~ControlMask) | ((data & ControlMask) ^ Phi2In);
        lastControl = data;
    }

    internal void SyncWithCpu()
    {
        if (pauseTime > 0)
        {
            long elapsed = scheduler.GetTime(Phase.Phi2) - pauseTime;
            if (state == (Start | Count3))
            {
                if (elapsed >= 0)
                {
                    Value = unchecked((ushort)(Value - 1));
                    state = Start;
                }
                else if (elapsed < -1)
                {
                    // A CPU read can follow a cascade on the very same Phi2.
                    state = Start | Step;
                }
                pauseTime = -1;
                return;
            }

            scheduler.Cancel(skip);
            if (elapsed >= 0)
            {
                Value = unchecked((ushort)(Value - elapsed));
                Clock();
            }
        }
        if (pauseTime == 0)
            scheduler.Cancel(tick);
        pauseTime = -1;
    }

    internal void WakeUp()
    {
        pauseTime = 0;
        scheduler.Schedule(tick, 0, Phase.Phi1);
    }

    internal void Cascade()
    {
        // A quiet pulse cannot underflow. Defer its single decrement until the
        // next pulse or CPU access, whichever comes first.
        if (scheduler.Phase == Phase.Phi2)
        {
            if (state == (Start | Count3) && pauseTime > 0 && scheduler.GetTime(Phase.Phi2) >= pauseTime)
            {
                Value = unchecked((ushort)(Value - 1));
                state = Start;
                pauseTime = -1;
            }
            if (state == Start && Value != 0 && pauseTime == -1)
            {
                state |= Count3;
                pauseTime = scheduler.GetTime(Phase.Phi1) + 1;
                return;
            }
        }
        SyncWithCpu();
        state |= Step;
        WakeUp();
    }

    private void Skip()
    {
        long elapsed = scheduler.GetTime(Phase.Phi1) - pauseTime;
        pauseTime = 0;
        Value = unchecked((ushort)(Value - elapsed));
        Tick();
    }

    private void Tick()
    {
        Clock();
        const int transient = Output | ForceLoad | Load1 | Load;
        const int steady = Start | Phi2In | Count2 | Count3;
        if ((state & transient) == 0)
        {
            if ((state & steady) == steady && Value > 2)
            {
                pauseTime = scheduler.GetTime(Phase.Phi1) + 1;
                scheduler.Schedule(skip, Value - 1);
                return;
            }
            if ((state & Count3) == 0 && (!Started || (state & (Phi2In | Step)) == 0))
            {
                pauseTime = -1;
                return;
            }
        }
        scheduler.Schedule(tick, 1);
    }

    private void Clock()
    {
        if ((state & Count3) != 0)
            Value = unchecked((ushort)(Value - 1));

        int next = state & (Start | OneShot | Phi2In);
        if ((state & (Start | Phi2In)) == (Start | Phi2In))
            next |= Count2;
        if ((state & Count2) != 0 || (state & (Step | Start)) == (Step | Start))
            next |= Count3;
        next |= (state & (ForceLoad | OneShot | Load1 | OneShot0)) << 8;
        state = next;

        if (Value == 0 && (state & Count3) != 0)
        {
            state |= Load | Output;
            if ((state & (OneShot0 | OneShot1)) != 0)
                state &= ~(Start | Count2);
            pbToggle = (lastControl & 6) == 6 && !pbToggle;
            underflow();
        }
        if ((state & Load) != 0)
        {
            Value = latch;
            state &= ~Count3;
        }
    }
}
