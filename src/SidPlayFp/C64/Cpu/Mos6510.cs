// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2000 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/c64/CPU/mos6510.h, mos6510.cpp and flags.h.

namespace SidPlayFp.C64;

internal interface ICpuBus
{
    byte Read(ushort address);
    void Write(ushort address, byte value);
}

internal sealed class CpuHaltException(byte opcode, ushort address)
    : InvalidOperationException($"Illegal instruction ${opcode:x2} at address ${address:x4}")
{
    internal byte Opcode { get; } = opcode;
    internal ushort Address { get; } = address;
}

/// <summary>
/// NMOS 6510. Each event executes one phi2 microcycle, or an uninterrupted
/// batch if the scheduler permits. RDY can stall reads but never writes.
/// </summary>
internal sealed partial class Mos6510
{
    internal const int InterruptBit = 2;

    // cycleCount is (opcode << 3) + subcycle. Interrupts already pending in
    // a previous instruction use -NoInterrupt, so all subcycles compare later.
    private const int NoInterrupt = 65536;
    private const int InterruptDelay = 2;
    private readonly EventScheduler scheduler;
    private readonly ICpuBus bus;
    private readonly ScheduledEvent running;
    private readonly ScheduledEvent stalled;
    private readonly ScheduledEvent removeIrq;

    private int cycleCount;
    private int interruptCycle;
    private bool irqAsserted;
    private bool nmiPending;
    private bool resetPending;
    private bool rdy;
    private bool pageCarry;
    private bool hardwareInterrupt;
    private bool stalledOnDummyRead;

    private Flags flags;
    private ushort pc;
    private ushort address;
    private ushort pointer;
    private byte data;
    private byte sp;
    private byte a;
    private byte x;
    private byte y;

    internal ushort ProgramCounter => pc;
    internal int CycleCount => cycleCount;
    internal byte Accumulator => a;
    internal byte X => x;
    internal byte Y => y;
    internal byte StackPointer => sp;
    internal byte Status => flags.Value;

    internal Mos6510(EventScheduler scheduler, ICpuBus bus)
    {
        this.scheduler = scheduler;
        this.bus = bus;
        running = new ScheduledEvent(EventWithoutSteals);
        stalled = new ScheduledEvent(EventWithSteals);
        removeIrq = new ScheduledEvent(RemoveIrq);
        Initialise();
    }

    private void Initialise()
    {
        sp = 0xff;
        cycleCount = 6; // BRK's final Fetch slot
        if (trace != null) trace.Start = -1;
        flags = default;
        pc = 0;
        irqAsserted = nmiPending = resetPending = false;
        interruptCycle = NoInterrupt;
        rdy = true;
        hardwareInterrupt = false;

        // A reset may also be requested while the scheduler is running.
        scheduler.Cancel(running);
        scheduler.Cancel(stalled);
        scheduler.Cancel(removeIrq);
        scheduler.Schedule(running, 0, Phase.Phi2);
    }

    internal void Reset()
    {
        Initialise();
        bus.Write(0, 0x2f);
        bus.Write(1, 0x37);
        address = bus.Read(0xfffc);
        address |= (ushort)(bus.Read(0xfffd) << 8);
        pc = address;
    }

    internal void TriggerReset()
    {
        // Abort the current instruction and take the BRK path with the reset vector.
        Initialise();
        cycleCount = 0;
        resetPending = true;
        CalculateInterruptTriggerCycle();
    }

    internal void TriggerNmi()
    {
        nmiPending = true;
        CalculateInterruptTriggerCycle();
        if (!rdy)
            WakeStalledCpu();
    }

    internal void TriggerIrq()
    {
        irqAsserted = true;
        CalculateInterruptTriggerCycle();
        if (!rdy && interruptCycle == cycleCount)
            WakeStalledCpu();
    }

    private void WakeStalledCpu()
    {
        scheduler.Cancel(stalled);
        scheduler.Schedule(stalled, 0, Phase.Phi2);
    }

    internal void ClearIrq()
    {
        irqAsserted = false;
        scheduler.Cancel(removeIrq);
        scheduler.Schedule(removeIrq, InterruptDelay, Phase.Phi1);
    }

    private void RemoveIrq()
    {
        if (!resetPending && !nmiPending)
            interruptCycle = NoInterrupt;
    }

    internal void SetRdy(bool ready)
    {
        if (rdy == ready)
            return;
        rdy = ready;
        scheduler.Cancel(ready ? stalled : running);
        scheduler.Schedule(ready ? running : stalled, 0, Phase.Phi2);
    }

    private void EventWithoutSteals()
    {
        do
        {
            Execute(Instructions[cycleCount++]);
        }
        while (rdy && scheduler.ClockCpu());
        if (rdy)
            scheduler.Schedule(running, 1);
    }

    private void EventWithSteals()
    {
        CpuCycle step = Instructions[cycleCount];
        if (!CanSteal(step))
        {
            cycleCount++;
            Execute(step);
            if (!rdy)
                scheduler.Schedule(stalled, 1);
            return;
        }

        // CLI and SEI can change I even when the corresponding read is stalled.
        switch (cycleCount)
        {
            case 0x58 << 3: // CLI
                flags.I = false;
                if (irqAsserted && interruptCycle == NoInterrupt)
                    interruptCycle = -NoInterrupt;
                break;
            case 0x78 << 3: // SEI
                flags.I = true;
                if (!resetPending && !nmiPending && cycleCount <= interruptCycle + InterruptDelay)
                    interruptCycle = NoInterrupt;
                break;
            case (0x93 << 3) + 3: // SHA (zp),Y
            case (0x9b << 3) + 2: // SHS abs,Y
            case (0x9c << 3) + 2: // SHY abs,X
            case (0x9e << 3) + 2: // SHX abs,Y
            case (0x9f << 3) + 2: // SHA abs,Y
                stalledOnDummyRead = true;
                break;
        }

        // Only the first interrupt-delay clock can pass during an RDY stall.
        if (interruptCycle == cycleCount)
            interruptCycle--;
    }

    private bool CheckInterrupts() => resetPending || nmiPending || (irqAsserted && !flags.I);

    private void CalculateInterruptTriggerCycle()
    {
        if (interruptCycle == NoInterrupt && CheckInterrupts())
            interruptCycle = cycleCount;
    }

    private void InterruptsAndNextOpcode()
    {
        if (cycleCount > interruptCycle + InterruptDelay)
        {
            trace?.Dump(this, interrupt: true);
            bus.Read(pc);
            cycleCount = 0;
            hardwareInterrupt = true;
            interruptCycle = NoInterrupt;
        }
        else
        {
            FetchNextOpcode();
        }
    }

    private void FetchNextOpcode()
    {
        trace?.Dump(this, interrupt: false);
        stalledOnDummyRead = false;
        ushort opcodeAddress = pc;
        cycleCount = bus.Read(pc) << 3;
        pc++;

        // A JMP to itself can only be skipped in RAM/ROM. Exclude the processor
        // port, I/O and operands straddling a boundary, as in libsidplayfp 3.3.0.
        if (cycleCount == (0x4c << 3) && rdy &&
            (opcodeAddress is > 1 and < 0xcffe or >= 0xe000 and < 0xfffe) &&
            bus.Read(pc) == (byte)opcodeAddress && bus.Read((ushort)(pc + 1)) == opcodeAddress >> 8 &&
            !CheckInterrupts())
        {
            scheduler.SkipCpuLoops(3);
        }

        if (!CheckInterrupts())
            interruptCycle = NoInterrupt;
        else if (interruptCycle != NoInterrupt)
            interruptCycle = -NoInterrupt;
    }

    // Bits 4 and 5 are generated when pushing status. Neither has a latch.
    private struct Flags
    {
        internal bool C, Z, I, D, V, N;

        internal void SetNZ(byte value)
        {
            Z = value == 0;
            N = (value & 0x80) != 0;
        }

        internal byte Value
        {
            readonly get => (byte)((C ? 1 : 0) | (Z ? 2 : 0) | (I ? 4 : 0) | (D ? 8 : 0)
                | (V ? 0x40 : 0) | (N ? 0x80 : 0));
            set
            {
                C = (value & 1) != 0;
                Z = (value & 2) != 0;
                I = (value & 4) != 0;
                D = (value & 8) != 0;
                V = (value & 0x40) != 0;
                N = (value & 0x80) != 0;
            }
        }
    }
}
