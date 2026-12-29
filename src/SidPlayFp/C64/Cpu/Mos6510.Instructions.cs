// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2000 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/c64/CPU/mos6510.cpp.

using static SidPlayFp.C64.CpuCycle;

namespace SidPlayFp.C64;

internal sealed partial class Mos6510
{
    // A return ends this microcycle. A break completes the instruction and
    // uses this same bus cycle for interrupt recognition or the next fetch.
    private void Execute(CpuCycle step)
    {
        switch (step)
        {
            case Next:
                break;
            case Fetch:
                FetchNextOpcode();
                return;
            case Jam:
                throw new CpuHaltException((byte)(cycleCount >> 3), (ushort)(pc - 1));
            case Idle:
                return;
            case DummyFetch:
                bus.Read(pc);
                return;
            case Operand:
                data = bus.Read(pc);
                if (!hardwareInterrupt)
                    pc++;
                if (trace != null) trace.Operand = data;
                return;

            // Address generation. Indexed loads skip the speculative read
            // when the low-byte sum fits. Stores and RMW always perform it.
            case AddrLo:
            case AddrLoX:
            case AddrLoY:
                address = bus.Read(pc);
                pc++;
                if (trace != null) trace.Operand = address;
                if (step == AddrLoX)
                    address = (byte)(address + x);
                else if (step == AddrLoY)
                    address = (byte)(address + y);
                return;
            case AddrHi:
            case AddrHiX:
            case AddrHiXSkip:
            case AddrHiY:
            case AddrHiYSkip:
                if (step != AddrHi)
                    IndexAddress(step is AddrHiX or AddrHiXSkip ? x : y);
                address = WithHigh(address, bus.Read(pc));
                pc++;
                if (trace != null) trace.Operand = WithHigh(trace.Operand, (byte)(address >> 8));
                if (!pageCarry && step is AddrHiXSkip or AddrHiYSkip)
                    cycleCount++;
                return;
            case PtrLo:
                pointer = bus.Read(pc);
                pc++;
                if (trace != null) trace.Operand = pointer;
                return;
            case PtrHi:
                pointer = WithHigh(pointer, bus.Read(pc));
                pc++;
                if (trace != null) trace.Operand = WithHigh(trace.Operand, (byte)(pointer >> 8));
                return;
            case IndexPtrX:
                pointer = WithLow(pointer, (byte)(pointer + x));
                return;
            case TargetLo:
                address = bus.Read(pointer);
                return;
            case TargetHi:
            case TargetHiY:
            case TargetHiYSkip:
                if (step != TargetHi)
                    IndexAddress(y);
                // The high byte stays on the same page, including JMP ($xxff).
                pointer = WithLow(pointer, (byte)(pointer + 1));
                address = WithHigh(address, bus.Read(pointer));
                if (!pageCarry && step == TargetHiYSkip)
                    cycleCount++;
                return;
            case DummyRead:
                // A discarded read can still acknowledge a CIA interrupt.
                bus.Read(address);
                if (pageCarry)
                    address += 0x100;
                return;
            case ReadData:
                data = bus.Read(address);
                return;

            // Stack, interrupt vectors and control transfers.
            case PushPch:
                Push((byte)(pc >> 8));
                return;
            case PushPcl:
                Push((byte)pc);
                return;
            case BrkPushPcl:
                Push((byte)pc);
                address = resetPending ? (ushort)0xfffc : nmiPending ? (ushort)0xfffa : (ushort)0xfffe;
                resetPending = nmiPending = false;
                CalculateInterruptTriggerCycle();
                return;
            case PushStatus:
                Push((byte)(flags.Value | (hardwareInterrupt ? 0x20 : 0x30)));
                return;
            case PullStatus:
                flags.Value = Pop();
                CalculateInterruptTriggerCycle();
                return;
            case PullPcl:
                address = WithLow(address, Pop());
                return;
            case PullPch:
                address = WithHigh(address, Pop());
                return;
            case VectorLo:
                pc = WithLow(pc, bus.Read(address));
                hardwareInterrupt = false;
                return;
            case VectorHi:
                pc = WithHigh(pc, bus.Read((ushort)(address + 1)));
                flags.I = true;
                return;
            case Pha:
                Push(a);
                return;
            case Pla:
                flags.SetNZ(a = Pop());
                return;
            case Rts:
                bus.Read(address);
                pc = (ushort)(address + 1);
                return;
            case Rti:
                pc = address;
                InterruptsAndNextOpcode();
                trace?.EndInterrupt();
                return;
            case Jmp:
                pc = address;
                break;
            case Bcc: Branch(!flags.C); return;
            case Bcs: Branch(flags.C); return;
            case Beq: Branch(flags.Z); return;
            case Bne: Branch(!flags.Z); return;
            case Bmi: Branch(flags.N); return;
            case Bpl: Branch(!flags.N); return;
            case Bvc: Branch(!flags.V); return;
            case Bvs: Branch(flags.V); return;
            case BranchFix:
                bus.Read(address);
                pc = (ushort)(pc + (data < 0x80 ? 0x100 : -0x100));
                return;

            case Clc: flags.C = false; break;
            case Cld: flags.D = false; break;
            case Clv: flags.V = false; break;
            case Sec: flags.C = true; break;
            case Sed: flags.D = true; break;
            case Cli:
                flags.I = false;
                CalculateInterruptTriggerCycle();
                break;
            case Sei:
                flags.I = true;
                InterruptsAndNextOpcode();
                RemoveIrq();
                return;

            // Register transfers and ALU operations.
            case Lda: flags.SetNZ(a = data); break;
            case Ldx: flags.SetNZ(x = data); break;
            case Ldy: flags.SetNZ(y = data); break;
            case Tax: flags.SetNZ(x = a); break;
            case Tay: flags.SetNZ(y = a); break;
            case Tsx: flags.SetNZ(x = sp); break;
            case Txa: flags.SetNZ(a = x); break;
            case Txs: sp = x; break;
            case Tya: flags.SetNZ(a = y); break;
            case Dex: flags.SetNZ(--x); break;
            case Dey: flags.SetNZ(--y); break;
            case Inx: flags.SetNZ(++x); break;
            case Iny: flags.SetNZ(++y); break;
            case And: flags.SetNZ(a &= data); break;
            case Ora: flags.SetNZ(a |= data); break;
            case Eor: flags.SetNZ(a ^= data); break;
            case Adc: AddWithCarry(); break;
            case Sbc: SubtractWithCarry(); break;
            case Cmp: Compare(a); break;
            case Cpx: Compare(x); break;
            case Cpy: Compare(y); break;
            case Bit:
                flags.Z = (a & data) == 0;
                flags.N = (data & 0x80) != 0;
                flags.V = (data & 0x40) != 0;
                break;
            case Asla: flags.SetNZ(a = ShiftLeft(a)); break;
            case Lsra: flags.SetNZ(a = ShiftRight(a)); break;
            case Rola: flags.SetNZ(a = RotateLeft(a)); break;
            case Rora: flags.SetNZ(a = RotateRight(a)); break;

            // Undocumented ALU operations. The two unstable immediate loads
            // use the same magic constants as the upstream VICE test cases.
            case Anc:
                flags.SetNZ(a &= data);
                flags.C = flags.N;
                break;
            case Alr: flags.SetNZ(a = ShiftRight((byte)(a & data))); break;
            case Arr: AndRotateRight(); break;
            case Ane: flags.SetNZ(a = (byte)((a | 0xef) & x & data)); break;
            case Lxa: flags.SetNZ(a = x = (byte)((a | 0xee) & data)); break;
            case Lax: flags.SetNZ(a = x = data); break;
            case Las: flags.SetNZ(a = x = sp = data &= sp); break;
            case Sbx:
                flags.C = (a & x) >= data;
                flags.SetNZ(x = (byte)((a & x) - data));
                break;

            case WriteData: bus.Write(address, data); return;
            case Sta: bus.Write(address, data = a); return;
            case Stx: bus.Write(address, data = x); return;
            case Sty: bus.Write(address, data = y); return;
            case Sax: bus.Write(address, data = (byte)(a & x)); return;
            case Sha: StoreHigh((byte)(a & x)); return;
            case Shs: StoreHigh(sp = (byte)(a & x)); return;
            case Shx: StoreHigh(x); return;
            case Shy: StoreHigh(y); return;

            // Each of these writes the original byte on this cycle. The
            // modified byte is written by WriteData on the following cycle.
            case Asl: case Lsr: case Rol: case Ror: case Inc: case Dec:
            case Slo: case Sre: case Rla: case Rra: case Isb: case Dcp:
                Modify(step);
                return;
            default:
                throw new InvalidOperationException("Unknown 6510 microcycle.");
        }
        InterruptsAndNextOpcode();
    }

    private static ushort WithLow(ushort value, byte low) => (ushort)((value & 0xff00) | low);
    private static ushort WithHigh(ushort value, byte high) => (ushort)((value & 0xff) | (high << 8));

    private void IndexAddress(byte index)
    {
        address += index;
        pageCarry = address > 0xff;
    }

    private void Push(byte value)
    {
        bus.Write((ushort)(0x100 | sp), value);
        sp--;
    }

    private byte Pop()
    {
        sp++;
        return bus.Read((ushort)(0x100 | sp));
    }

    private void Branch(bool taken)
    {
        if (!taken)
        {
            InterruptsAndNextOpcode();
            return;
        }

        bus.Read(pc);
        int sum = (byte)pc + data;
        pageCarry = (sum > 0xff) != (data > 0x7f);
        pc = address = WithLow(pc, (byte)sum);
        if (!pageCarry)
        {
            // A same-page branch omits BranchFix and defers a just-sampled IRQ.
            cycleCount++;
            if ((interruptCycle >> 3) == (cycleCount >> 3))
                interruptCycle += 2;
        }
    }

    private void StoreHigh(byte value)
    {
        data = value;
        byte high = (byte)(address >> 8);
        if (pageCarry)
            address = WithHigh(address, (byte)(high & data));
        else
            high++;

        // A VIC stall during the preceding throw-away read removes the ADH+1 mask.
        if (!stalledOnDummyRead)
            data &= high;
        bus.Write(address, data);
    }
}
