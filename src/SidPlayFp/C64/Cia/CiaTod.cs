// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2024 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2009-2024 VICE Project
// Copyright 2007-2010 Antti Lankila
// Copyright 2000 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0 src/c64/CIA/tod.h and .cpp.

namespace SidPlayFp.C64;

/// <summary>Time of day, read latch and alarm comparator in packed BCD.</summary>
internal sealed class CiaTod
{
    private const int Tenths = 0, Seconds = 1, Minutes = 2, Hours = 3;
    private readonly EventScheduler scheduler;
    private readonly CiaInterrupt interrupts;
    private readonly byte[] registers;
    private readonly ScheduledEvent tick;
    private readonly byte[] clock = new byte[4], latch = new byte[4], alarm = new byte[4];
    private long cycles;
    private long period = (long)int.MaxValue << 7;
    private int divider;
    private bool latched, stopped;

    internal CiaTod(EventScheduler scheduler, CiaInterrupt interrupts, byte[] registers)
    {
        this.scheduler = scheduler;
        this.interrupts = interrupts;
        this.registers = registers;
        tick = new ScheduledEvent(Tick);
    }

    internal void Reset()
    {
        cycles = divider = 0;
        Array.Clear(clock);
        clock[Hours] = 1;
        clock.CopyTo(latch, 0);
        Array.Clear(alarm);
        latched = false;
        stopped = true;
        scheduler.Cancel(tick);
        scheduler.Schedule(tick, 0, Phase.Phi1);
    }

    internal void SetPeriod(int rate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
        period = (long)rate << 7;
    }

    internal byte Read(int reg)
    {
        if (!latched)
            clock.CopyTo(latch, 0);
        if (reg == Tenths)
            latched = false;
        else if (reg == Hours)
            latched = true;
        return latch[reg];
    }

    internal void Write(int reg, byte data)
    {
        bool settingAlarm = (registers[0x0f] & 0x80) != 0;
        switch (reg)
        {
            case Tenths:
                data &= 0x0f;
                break;
            case Hours:
                data &= 0x9f;
                if (!settingAlarm && (data & 0x1f) == 0x12)
                    data ^= 0x80;
                break;
            default:
                data &= 0x7f;
                break;
        }

        if (!settingAlarm)
        {
            if (reg == Tenths && stopped)
            {
                divider = 0;
                stopped = false;
            }
            else if (reg == Hours)
                stopped = true;
        }
        byte[] destination = settingAlarm ? alarm : clock;
        if (destination[reg] != data)
        {
            destination[reg] = data;
            CheckAlarm();
        }
    }

    private void Tick()
    {
        cycles += period;
        scheduler.Schedule(tick, cycles >> 7);
        cycles &= 0x7f;
        if (stopped)
            return;

        // The mirrored ring counter visits 0, 4, 6, 7, 3, 1. CRA bit 7
        // selects the fifth (50 Hz) or sixth (60 Hz) tick of each tenth.
        if (divider == (1 | ((registers[0x0e] & 0x80) >> 6)))
        {
            divider = 0;
            Advance();
            CheckAlarm();
        }
        else
            divider = (divider >> 1) | ((~divider << 2) & 4);
    }

    private void Advance()
    {
        // Preserve the hardware's individual counter widths even for non-BCD writes.
        clock[Tenths] = (byte)((clock[Tenths] + 1) & 15);
        if (clock[Tenths] != 10)
            return;
        clock[Tenths] = 0;
        if (!Carry(Seconds) || !Carry(Minutes))
            return;

        int low = clock[Hours] & 15;
        int high = (clock[Hours] >> 4) & 1;
        int pm = clock[Hours] & 0x80;
        if ((low == 2 && high == 1) || (low == 9 && high == 0))
        {
            low = high;
            high ^= 1;
        }
        else
        {
            low = (low + 1) & 15;
            if (low == 2 && high == 1)
                pm ^= 0x80;
        }
        clock[Hours] = (byte)(low | (high << 4) | pm);
    }

    private bool Carry(int reg)
    {
        int low = (clock[reg] + 1) & 15;
        int high = clock[reg] >> 4;
        if (low == 10)
        {
            low = 0;
            high = (high + 1) & 7;
            if (high == 6)
            {
                clock[reg] = 0;
                return true;
            }
        }
        clock[reg] = (byte)(low | (high << 4));
        return false;
    }

    private void CheckAlarm()
    {
        if (clock.AsSpan().SequenceEqual(alarm))
            interrupts.Trigger(CiaInterrupt.Alarm);
    }
}
