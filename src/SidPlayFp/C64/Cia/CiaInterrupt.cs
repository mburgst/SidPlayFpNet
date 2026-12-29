// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2022 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2009-2014 VICE Project
// Copyright 2007-2010 Antti Lankila
// Copyright 2000 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0 src/c64/CIA/interrupt.h,
// interrupt.cpp and the two interrupt source models in mos652x.h and .cpp.

namespace SidPlayFp.C64;

/// <summary>Interrupt control, latched sources and the delayed interrupt pin.</summary>
internal sealed class CiaInterrupt
{
    internal const int TimerA = 1, TimerB = 2, Alarm = 4, Serial = 8;
    private const int Request = 0x80;
    private readonly EventScheduler scheduler;
    private readonly Action<bool> interrupt;
    private readonly ScheduledEvent trigger, update, setIrq, clearIrq;
    private long lastClear, lastSet;
    private int mask, data, temporary;
    private bool scheduled, asserted;
    private bool newCia;

    internal CiaInterrupt(EventScheduler scheduler, Action<bool> interrupt)
    {
        this.scheduler = scheduler;
        this.interrupt = interrupt;
        trigger = new ScheduledEvent(TriggerInterrupt);
        update = new ScheduledEvent(UpdateData);
        setIrq = new ScheduledEvent(SetIrq);
        clearIrq = new ScheduledEvent(ClearIrq);
    }

    internal void SetModel(CiaModel model)
    {
        Reset();
        newCia = model == CiaModel.Mos8521;
    }

    internal void Reset()
    {
        lastClear = lastSet = 0;
        mask = data = temporary = 0;
        scheduler.Cancel(update);
        scheduler.Cancel(setIrq);
        scheduler.Cancel(clearIrq);
        scheduler.Cancel(trigger);
        scheduled = asserted = false;
    }

    private bool Acknowledging => scheduler.GetTime(Phase.Phi2) == lastClear + 1;

    internal void Set(byte value)
    {
        if ((value & Request) != 0)
            mask |= value & ~Request;
        else
            mask &= ~value;
        if (!Acknowledging)
            Trigger(0);
        lastSet = scheduler.GetTime(Phase.Phi2);
    }

    internal byte Clear()
    {
        lastClear = scheduler.GetTime(Phase.Phi2);
        if (!scheduler.IsPending(clearIrq))
            scheduler.Schedule(clearIrq, 0, Phase.Phi1);
        if (!scheduler.IsPending(update))
        {
            scheduler.Schedule(update, 1, Phase.Phi1);
            temporary = 0;
        }
        byte previous = (byte)data;
        if (!newCia)
            data &= Request;
        return previous;
    }

    internal void Trigger(int source)
    {
        data |= source;
        temporary |= source;
        if (((source == 0 ? data : source) & mask) != 0)
        {
            if (!scheduled)
            {
                scheduler.Schedule(trigger, newCia ? 0 : 1, Phase.Phi1);
                scheduled = true;
            }
        }
        else if (source == 0 && scheduled && scheduler.GetTime(Phase.Phi2) == lastSet + 1)
        {
            scheduler.Cancel(trigger);
            scheduled = false;
        }

        // On a 6526 an underflow of timer B in the acknowledge cycle can
        // request an interrupt while leaving its source bit clear.
        if (!newCia && source == TimerB && Acknowledging)
        {
            data &= ~TimerB;
            temporary &= ~TimerB;
        }
    }

    private void TriggerInterrupt()
    {
        if ((data & Request) == 0)
        {
            data |= Request;
            if (newCia)
            {
                temporary |= Request;
                if (Acknowledging)
                    scheduler.Schedule(setIrq, 1, Phase.Phi1);
            }
            SetIrq();
        }
        scheduled = false;
    }

    private void UpdateData()
    {
        data = temporary;
        if (Acknowledging)
        {
            scheduler.Schedule(update, 1, Phase.Phi1);
            temporary = 0;
        }
    }

    private void SetIrq()
    {
        if (Acknowledging || asserted)
            return;
        interrupt(true);
        asserted = true;
    }

    private void ClearIrq()
    {
        if (!asserted)
            return;
        interrupt(false);
        asserted = false;
    }
}
