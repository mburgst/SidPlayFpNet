// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2022 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2009-2014 VICE Project
// Copyright 2007-2010 Antti Lankila
// Copyright 2000-2001 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0 src/c64/CIA/mos652x.h and .cpp
// and the C64 wiring in src/c64/c64cia.h.

namespace SidPlayFp.C64;

public enum CiaModel { Mos6526, Mos8521, Mos6526W4485 }

/// <summary>
/// Complex Interface Adapter. CIA1 drives IRQ and light pen. CIA2 signals NMI
/// on assertion only, so its interrupt callback ignores the falling edge.
/// </summary>
internal sealed class Mos652x
{
    private const int Pra = 0, Prb = 1, Ddra = 2, Ddrb = 3;
    private const int TaLo = 4, TaHi = 5, TbLo = 6, TbHi = 7;
    private const int TodTenths = 8, TodHours = 11, Sdr = 12, Icr = 13, Cra = 14, Crb = 15;

    private readonly EventScheduler scheduler;
    private readonly Action<bool>? lightpen;
    private readonly byte[] registers = new byte[16];
    private readonly CiaTimer timerA, timerB;
    private readonly CiaInterrupt interrupts;
    private readonly CiaTod tod;
    private readonly CiaSerialPort serial;
    private readonly ScheduledEvent cascade;

    internal ushort LastTimerA { get; private set; }

    internal Mos652x(EventScheduler scheduler, Action<bool> interrupt, Action<bool>? lightpen = null)
    {
        this.scheduler = scheduler;
        this.lightpen = lightpen;
        interrupts = new CiaInterrupt(scheduler, interrupt);
        timerA = new CiaTimer(scheduler, UnderflowA);
        timerB = new CiaTimer(scheduler, () => interrupts.Trigger(CiaInterrupt.TimerB));
        tod = new CiaTod(scheduler, interrupts, registers);
        serial = new CiaSerialPort(scheduler, interrupts);
        cascade = new ScheduledEvent(timerB.Cascade);
        Reset();
    }

    internal void Reset()
    {
        LastTimerA = 0;
        Array.Clear(registers);
        serial.Reset();
        timerA.Reset();
        timerB.Reset();
        interrupts.Reset();
        tod.Reset();
        scheduler.Cancel(cascade);
    }

    internal void SetModel(CiaModel model)
    {
        serial.Model4485 = model == CiaModel.Mos6526W4485;
        interrupts.SetModel(model);
    }

    internal void SetDayOfTimeRate(int rate) => tod.SetPeriod(rate);

    private void UnderflowA()
    {
        if ((registers[Cra] & 0x40) != 0)
            serial.Handle();
        interrupts.Trigger(CiaInterrupt.TimerA);
        // Timer B must finish its Phi1 transition before seeing the CNT pulse.
        if ((registers[Crb] & 0x41) == 0x41 && timerB.Started)
            scheduler.Schedule(cascade, 0, Phase.Phi2);
    }

    private byte AdjustPortB()
    {
        int data = registers[Prb] | (registers[Ddrb] ^ 0xff);
        if ((registers[Cra] & 2) != 0)
            data = (data & 0xbf) | (timerA.PortBit(registers[Cra]) ? 0x40 : 0);
        if ((registers[Crb] & 2) != 0)
            data = (data & 0x7f) | (timerB.PortBit(registers[Crb]) ? 0x80 : 0);
        return (byte)data;
    }

    internal byte Read(byte addr)
    {
        addr &= 15;
        timerA.SyncWithCpu();
        timerA.WakeUp();
        timerB.SyncWithCpu();
        timerB.WakeUp();
        return addr switch
        {
            Pra => (byte)(registers[Pra] | (registers[Ddra] ^ 0xff)),
            Prb => AdjustPortB(),
            TaLo => (byte)(timerA.Value & 0xff),
            TaHi => (byte)(timerA.Value >> 8),
            TbLo => (byte)(timerB.Value & 0xff),
            TbHi => (byte)(timerB.Value >> 8),
            >= TodTenths and <= TodHours => tod.Read(addr - TodTenths),
            Icr => interrupts.Clear(),
            Cra => (byte)((registers[Cra] & 0xee) | (timerA.Started ? 1 : 0)),
            Crb => (byte)((registers[Crb] & 0xee) | (timerB.Started ? 1 : 0)),
            _ => registers[addr]
        };
    }

    internal void Write(byte addr, byte data)
    {
        int reg = addr & 15;
        timerA.SyncWithCpu();
        timerB.SyncWithCpu();
        byte old = registers[reg];
        registers[reg] = data;
        switch (reg)
        {
            case Prb:
            case Ddrb:
                lightpen?.Invoke(((registers[Prb] | ~registers[Ddrb]) & 0x10) != 0);
                break;
            case TaLo: timerA.LatchLo(data); break;
            case TaHi: timerA.LatchHi(data); break;
            case TbLo: timerB.LatchLo(data); break;
            case TbHi: timerB.LatchHi(data); break;
            case >= TodTenths and <= TodHours:
                tod.Write(reg - TodTenths, data);
                break;
            case Sdr:
                serial.StartSdr();
                break;
            case Icr:
                interrupts.Set(data);
                break;
            case Cra:
                if (((data ^ old) & 0x40) != 0)
                    serial.SwitchDirection((data & 0x40) == 0);
                timerA.SetControl(data, (data & ~old & 1) != 0);
                break;
            case Crb:
                timerB.SetControl((byte)(data | ((data & 0x40) >> 1)), (data & ~old & 1) != 0);
                break;
        }
        timerA.WakeUp();
        timerB.WakeUp();

        // c64cia1 tracks writes to the two original addresses only.
        if ((addr == TaLo || addr == TaHi) && timerA.Value != 0)
            LastTimerA = timerA.Value;
    }
}
