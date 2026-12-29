// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2020 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2009-2014 VICE Project
// Copyright 2007-2010 Antti Lankila
// Copyright 2000 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0 src/c64/CIA/SerialPort.h and .cpp.

namespace SidPlayFp.C64;

/// <summary>Timer A drives two CNT transitions per transmitted bit.</summary>
internal sealed class CiaSerialPort
{
    private readonly EventScheduler scheduler;
    private readonly ScheduledEvent flipCnt, flipFake, startSdr, signal;
    private long lastSync;
    private int count, cnt, history;
    private bool loaded, pending, forceFinish;
    internal bool Model4485 { get; set; }

    internal CiaSerialPort(EventScheduler scheduler, CiaInterrupt interrupts)
    {
        this.scheduler = scheduler;
        flipCnt = new ScheduledEvent(FlipCnt);
        flipFake = new ScheduledEvent(static () => { });
        startSdr = new ScheduledEvent(Load);
        signal = new ScheduledEvent(() => interrupts.Trigger(CiaInterrupt.Serial));
    }

    internal void Reset()
    {
        scheduler.Cancel(flipCnt);
        scheduler.Cancel(flipFake);
        scheduler.Cancel(startSdr);
        scheduler.Cancel(signal);
        count = history = 0;
        cnt = 1;
        loaded = pending = forceFinish = false;
        lastSync = scheduler.GetTime(Phase.Phi1);
    }

    internal void StartSdr() => scheduler.Schedule(startSdr, 1);

    private void Load()
    {
        if (loaded)
            pending = true;
        else
            loaded = true;
    }

    private void SyncCntHistory()
    {
        long time = scheduler.GetTime(Phase.Phi1);
        // Only the last eight samples fit in the history register.
        long clocks = Math.Min(8, time - lastSync);
        lastSync = time;
        for (int i = 0; i < clocks; ++i)
            history = ((history << 1) | cnt) & 0xff;
    }

    private void ScheduleInterrupt()
    {
        scheduler.Cancel(signal);
        scheduler.Schedule(signal, 2);
    }

    internal void SwitchDirection(bool input)
    {
        SyncCntHistory();
        if ((count > 1 && count < 15) || (count == 15 && (history & 4) == 0))
            ScheduleInterrupt();

        if (input)
        {
            int mask = Model4485 ? 7 : 6;
            forceFinish = (history & mask) != mask || (count != 2 && scheduler.Remaining(flipCnt) == 1);
        }
        else if (forceFinish)
        {
            ScheduleInterrupt();
            forceFinish = false;
        }

        cnt = 1;
        history |= 1;
        scheduler.Cancel(flipCnt);
        scheduler.Cancel(flipFake);
        count = 0;
        loaded = pending = false;
    }

    internal void Handle()
    {
        if (loaded && count == 0)
            count = 16;
        if (count == 0)
            return;
        if (scheduler.IsPending(flipFake) || scheduler.IsPending(flipCnt))
        {
            scheduler.Cancel(flipFake);
            scheduler.Schedule(flipFake, 2);
        }
        else
            scheduler.Schedule(flipCnt, 2);
    }

    private void FlipCnt()
    {
        if (count == 0)
            return;
        SyncCntHistory();
        cnt ^= 1;
        if (--count == 1)
        {
            ScheduleInterrupt();
            loaded = pending;
            pending = false;
        }
    }
}
