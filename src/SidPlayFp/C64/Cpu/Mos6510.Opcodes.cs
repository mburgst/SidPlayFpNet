// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2000 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/c64/CPU/opcodes.h and mos6510.cpp.

using static SidPlayFp.C64.CpuCycle;

namespace SidPlayFp.C64;

// Micro-operations in the order used by CanSteal. Only writes can proceed under RDY low.
internal enum CpuCycle : byte
{
    Jam, Next, Fetch, Operand, DummyFetch, DummyRead, Idle, BranchFix,
    AddrLo, AddrLoX, AddrLoY, AddrHi, AddrHiX, AddrHiXSkip, AddrHiY, AddrHiYSkip,
    PtrLo, PtrHi, IndexPtrX, TargetLo, TargetHi, TargetHiY, TargetHiYSkip, ReadData,
    PullStatus, PullPcl, PullPch, VectorLo, VectorHi,
    Adc, Alr, Anc, And, Ane, Arr, Asla, Bcc, Bcs, Beq, Bit, Bmi, Bne, Bpl, Bvc, Bvs,
    Clc, Cld, Cli, Clv, Cmp, Cpx, Cpy, Dex, Dey, Eor, Inx, Iny, Jmp, Las, Lax, Lda,
    Ldx, Ldy, Lsra, Lxa, Ora, Pla, Rola, Rora, Rti, Rts, Sbc, Sbx, Sec, Sed, Sei,
    Tax, Tay, Tsx, Txa, Txs, Tya,

    // Write cycles. Read-modify-write instructions write the original value first.
    WriteData, PushPch, PushPcl, BrkPushPcl, PushStatus, Pha, Sta, Stx, Sty,
    Sax, Sha, Shs, Shx, Shy, Asl, Dcp, Dec, Inc, Isb, Lsr, Rla, Rol, Ror, Rra, Slo, Sre
}

internal sealed partial class Mos6510
{
    private static readonly CpuCycle[] Instructions = BuildInstructionTable();

    private static bool CanSteal(CpuCycle step) => step < WriteData;

    // Expanded from both switches in MOS6510::buildInstructionTable. Keep each
    // opcode's eight slots so interrupt comparisons use the same subcycle numbers.
    // The final operation of many instructions also fetches the next opcode.
    private static CpuCycle[] BuildInstructionTable()
    {
        var table = new CpuCycle[256 * 8];

        void Set(int opcode, params ReadOnlySpan<CpuCycle> steps)
        {
            int start = opcode << 3;
            steps.CopyTo(table.AsSpan(start, 7));
            table[start + steps.Length] = Next;
        }

        Set(0x00, Operand, PushPch, BrkPushPcl, PushStatus, VectorLo, VectorHi, Fetch);  // BRKn
        Set(0x01, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Ora);  // ORAix
        Set(0x02, Jam);  // JAM
        Set(0x03, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Slo, WriteData);  // SLOix
        Set(0x04, AddrLo, ReadData);  // NOPz
        Set(0x05, AddrLo, ReadData, Ora);  // ORAz
        Set(0x06, AddrLo, ReadData, Asl, WriteData);  // ASLz
        Set(0x07, AddrLo, ReadData, Slo, WriteData);  // SLOz
        Set(0x08, DummyFetch, PushStatus);  // PHPn
        Set(0x09, Operand, Ora);  // ORAb
        Set(0x0a, DummyFetch, Asla);  // ASLn
        Set(0x0b, Operand, Anc);  // ANCb
        Set(0x0c, AddrLo, AddrHi, ReadData);  // NOPa
        Set(0x0d, AddrLo, AddrHi, ReadData, Ora);  // ORAa
        Set(0x0e, AddrLo, AddrHi, ReadData, Asl, WriteData);  // ASLa
        Set(0x0f, AddrLo, AddrHi, ReadData, Slo, WriteData);  // SLOa

        Set(0x10, Operand, Bpl, BranchFix);  // BPLr
        Set(0x11, PtrLo, TargetLo, TargetHiYSkip, DummyRead, ReadData, Ora);  // ORAiy
        Set(0x12, Jam);  // JAM
        Set(0x13, PtrLo, TargetLo, TargetHiY, DummyRead, ReadData, Slo, WriteData);  // SLOiy
        Set(0x14, AddrLoX, Idle, ReadData);  // NOPzx
        Set(0x15, AddrLoX, Idle, ReadData, Ora);  // ORAzx
        Set(0x16, AddrLoX, Idle, ReadData, Asl, WriteData);  // ASLzx
        Set(0x17, AddrLoX, Idle, ReadData, Slo, WriteData);  // SLOzx
        Set(0x18, DummyFetch, Clc);  // CLCn
        Set(0x19, AddrLo, AddrHiYSkip, DummyRead, ReadData, Ora);  // ORAay
        Set(0x1a, DummyFetch);  // NOPn
        Set(0x1b, AddrLo, AddrHiY, DummyRead, ReadData, Slo, WriteData);  // SLOay
        Set(0x1c, AddrLo, AddrHiXSkip, DummyRead, ReadData);  // NOPax
        Set(0x1d, AddrLo, AddrHiXSkip, DummyRead, ReadData, Ora);  // ORAax
        Set(0x1e, AddrLo, AddrHiX, DummyRead, ReadData, Asl, WriteData);  // ASLax
        Set(0x1f, AddrLo, AddrHiX, DummyRead, ReadData, Slo, WriteData);  // SLOax

        Set(0x20, AddrLo, Idle, PushPch, PushPcl, AddrHi, Jmp);  // JSRw
        Set(0x21, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, And);  // ANDix
        Set(0x22, Jam);  // JAM
        Set(0x23, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Rla, WriteData);  // RLAix
        Set(0x24, AddrLo, ReadData, Bit);  // BITz
        Set(0x25, AddrLo, ReadData, And);  // ANDz
        Set(0x26, AddrLo, ReadData, Rol, WriteData);  // ROLz
        Set(0x27, AddrLo, ReadData, Rla, WriteData);  // RLAz
        Set(0x28, DummyFetch, Idle, PullStatus);  // PLPn
        Set(0x29, Operand, And);  // ANDb
        Set(0x2a, DummyFetch, Rola);  // ROLn
        Set(0x2b, Operand, Anc);  // ANCb
        Set(0x2c, AddrLo, AddrHi, ReadData, Bit);  // BITa
        Set(0x2d, AddrLo, AddrHi, ReadData, And);  // ANDa
        Set(0x2e, AddrLo, AddrHi, ReadData, Rol, WriteData);  // ROLa
        Set(0x2f, AddrLo, AddrHi, ReadData, Rla, WriteData);  // RLAa

        Set(0x30, Operand, Bmi, BranchFix);  // BMIr
        Set(0x31, PtrLo, TargetLo, TargetHiYSkip, DummyRead, ReadData, And);  // ANDiy
        Set(0x32, Jam);  // JAM
        Set(0x33, PtrLo, TargetLo, TargetHiY, DummyRead, ReadData, Rla, WriteData);  // RLAiy
        Set(0x34, AddrLoX, Idle, ReadData);  // NOPzx
        Set(0x35, AddrLoX, Idle, ReadData, And);  // ANDzx
        Set(0x36, AddrLoX, Idle, ReadData, Rol, WriteData);  // ROLzx
        Set(0x37, AddrLoX, Idle, ReadData, Rla, WriteData);  // RLAzx
        Set(0x38, DummyFetch, Sec);  // SECn
        Set(0x39, AddrLo, AddrHiYSkip, DummyRead, ReadData, And);  // ANDay
        Set(0x3a, DummyFetch);  // NOPn
        Set(0x3b, AddrLo, AddrHiY, DummyRead, ReadData, Rla, WriteData);  // RLAay
        Set(0x3c, AddrLo, AddrHiXSkip, DummyRead, ReadData);  // NOPax
        Set(0x3d, AddrLo, AddrHiXSkip, DummyRead, ReadData, And);  // ANDax
        Set(0x3e, AddrLo, AddrHiX, DummyRead, ReadData, Rol, WriteData);  // ROLax
        Set(0x3f, AddrLo, AddrHiX, DummyRead, ReadData, Rla, WriteData);  // RLAax

        Set(0x40, Operand, Idle, PullStatus, PullPcl, PullPch, Rti);  // RTIn
        Set(0x41, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Eor);  // EORix
        Set(0x42, Jam);  // JAM
        Set(0x43, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Sre, WriteData);  // SREix
        Set(0x44, AddrLo, ReadData);  // NOPz
        Set(0x45, AddrLo, ReadData, Eor);  // EORz
        Set(0x46, AddrLo, ReadData, Lsr, WriteData);  // LSRz
        Set(0x47, AddrLo, ReadData, Sre, WriteData);  // SREz
        Set(0x48, DummyFetch, Pha);  // PHAn
        Set(0x49, Operand, Eor);  // EORb
        Set(0x4a, DummyFetch, Lsra);  // LSRn
        Set(0x4b, Operand, Alr);  // ASRb
        Set(0x4c, AddrLo, AddrHi, Jmp);  // JMPw
        Set(0x4d, AddrLo, AddrHi, ReadData, Eor);  // EORa
        Set(0x4e, AddrLo, AddrHi, ReadData, Lsr, WriteData);  // LSRa
        Set(0x4f, AddrLo, AddrHi, ReadData, Sre, WriteData);  // SREa

        Set(0x50, Operand, Bvc, BranchFix);  // BVCr
        Set(0x51, PtrLo, TargetLo, TargetHiYSkip, DummyRead, ReadData, Eor);  // EORiy
        Set(0x52, Jam);  // JAM
        Set(0x53, PtrLo, TargetLo, TargetHiY, DummyRead, ReadData, Sre, WriteData);  // SREiy
        Set(0x54, AddrLoX, Idle, ReadData);  // NOPzx
        Set(0x55, AddrLoX, Idle, ReadData, Eor);  // EORzx
        Set(0x56, AddrLoX, Idle, ReadData, Lsr, WriteData);  // LSRzx
        Set(0x57, AddrLoX, Idle, ReadData, Sre, WriteData);  // SREzx
        Set(0x58, DummyFetch, Cli);  // CLIn
        Set(0x59, AddrLo, AddrHiYSkip, DummyRead, ReadData, Eor);  // EORay
        Set(0x5a, DummyFetch);  // NOPn
        Set(0x5b, AddrLo, AddrHiY, DummyRead, ReadData, Sre, WriteData);  // SREay
        Set(0x5c, AddrLo, AddrHiXSkip, DummyRead, ReadData);  // NOPax
        Set(0x5d, AddrLo, AddrHiXSkip, DummyRead, ReadData, Eor);  // EORax
        Set(0x5e, AddrLo, AddrHiX, DummyRead, ReadData, Lsr, WriteData);  // LSRax
        Set(0x5f, AddrLo, AddrHiX, DummyRead, ReadData, Sre, WriteData);  // SREax

        Set(0x60, Operand, Idle, PullPcl, PullPch, Rts);  // RTSn
        Set(0x61, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Adc);  // ADCix
        Set(0x62, Jam);  // JAM
        Set(0x63, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Rra, WriteData);  // RRAix
        Set(0x64, AddrLo, ReadData);  // NOPz
        Set(0x65, AddrLo, ReadData, Adc);  // ADCz
        Set(0x66, AddrLo, ReadData, Ror, WriteData);  // RORz
        Set(0x67, AddrLo, ReadData, Rra, WriteData);  // RRAz
        Set(0x68, DummyFetch, Idle, Pla);  // PLAn
        Set(0x69, Operand, Adc);  // ADCb
        Set(0x6a, DummyFetch, Rora);  // RORn
        Set(0x6b, Operand, Arr);  // ARRb
        Set(0x6c, PtrLo, PtrHi, TargetLo, TargetHi, Jmp);  // JMPi
        Set(0x6d, AddrLo, AddrHi, ReadData, Adc);  // ADCa
        Set(0x6e, AddrLo, AddrHi, ReadData, Ror, WriteData);  // RORa
        Set(0x6f, AddrLo, AddrHi, ReadData, Rra, WriteData);  // RRAa

        Set(0x70, Operand, Bvs, BranchFix);  // BVSr
        Set(0x71, PtrLo, TargetLo, TargetHiYSkip, DummyRead, ReadData, Adc);  // ADCiy
        Set(0x72, Jam);  // JAM
        Set(0x73, PtrLo, TargetLo, TargetHiY, DummyRead, ReadData, Rra, WriteData);  // RRAiy
        Set(0x74, AddrLoX, Idle, ReadData);  // NOPzx
        Set(0x75, AddrLoX, Idle, ReadData, Adc);  // ADCzx
        Set(0x76, AddrLoX, Idle, ReadData, Ror, WriteData);  // RORzx
        Set(0x77, AddrLoX, Idle, ReadData, Rra, WriteData);  // RRAzx
        Set(0x78, DummyFetch, Sei);  // SEIn
        Set(0x79, AddrLo, AddrHiYSkip, DummyRead, ReadData, Adc);  // ADCay
        Set(0x7a, DummyFetch);  // NOPn
        Set(0x7b, AddrLo, AddrHiY, DummyRead, ReadData, Rra, WriteData);  // RRAay
        Set(0x7c, AddrLo, AddrHiXSkip, DummyRead, ReadData);  // NOPax
        Set(0x7d, AddrLo, AddrHiXSkip, DummyRead, ReadData, Adc);  // ADCax
        Set(0x7e, AddrLo, AddrHiX, DummyRead, ReadData, Ror, WriteData);  // RORax
        Set(0x7f, AddrLo, AddrHiX, DummyRead, ReadData, Rra, WriteData);  // RRAax

        Set(0x80, Operand);  // NOPb
        Set(0x81, PtrLo, IndexPtrX, TargetLo, TargetHi, Sta);  // STAix
        Set(0x82, Operand);  // NOPb
        Set(0x83, PtrLo, IndexPtrX, TargetLo, TargetHi, Sax);  // SAXix
        Set(0x84, AddrLo, Sty);  // STYz
        Set(0x85, AddrLo, Sta);  // STAz
        Set(0x86, AddrLo, Stx);  // STXz
        Set(0x87, AddrLo, Sax);  // SAXz
        Set(0x88, DummyFetch, Dey);  // DEYn
        Set(0x89, Operand);  // NOPb
        Set(0x8a, DummyFetch, Txa);  // TXAn
        Set(0x8b, Operand, Ane);  // ANEb
        Set(0x8c, AddrLo, AddrHi, Sty);  // STYa
        Set(0x8d, AddrLo, AddrHi, Sta);  // STAa
        Set(0x8e, AddrLo, AddrHi, Stx);  // STXa
        Set(0x8f, AddrLo, AddrHi, Sax);  // SAXa

        Set(0x90, Operand, Bcc, BranchFix);  // BCCr
        Set(0x91, PtrLo, TargetLo, TargetHiY, DummyRead, Sta);  // STAiy
        Set(0x92, Jam);  // JAM
        Set(0x93, PtrLo, TargetLo, TargetHiY, DummyRead, Sha);  // SHAiy
        Set(0x94, AddrLoX, Idle, Sty);  // STYzx
        Set(0x95, AddrLoX, Idle, Sta);  // STAzx
        Set(0x96, AddrLoY, Idle, Stx);  // STXzy
        Set(0x97, AddrLoY, Idle, Sax);  // SAXzy
        Set(0x98, DummyFetch, Tya);  // TYAn
        Set(0x99, AddrLo, AddrHiY, DummyRead, Sta);  // STAay
        Set(0x9a, DummyFetch, Txs);  // TXSn
        Set(0x9b, AddrLo, AddrHiY, DummyRead, Shs);  // SHSay
        Set(0x9c, AddrLo, AddrHiX, DummyRead, Shy);  // SHYax
        Set(0x9d, AddrLo, AddrHiX, DummyRead, Sta);  // STAax
        Set(0x9e, AddrLo, AddrHiY, DummyRead, Shx);  // SHXay
        Set(0x9f, AddrLo, AddrHiY, DummyRead, Sha);  // SHAay

        Set(0xa0, Operand, Ldy);  // LDYb
        Set(0xa1, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Lda);  // LDAix
        Set(0xa2, Operand, Ldx);  // LDXb
        Set(0xa3, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Lax);  // LAXix
        Set(0xa4, AddrLo, ReadData, Ldy);  // LDYz
        Set(0xa5, AddrLo, ReadData, Lda);  // LDAz
        Set(0xa6, AddrLo, ReadData, Ldx);  // LDXz
        Set(0xa7, AddrLo, ReadData, Lax);  // LAXz
        Set(0xa8, DummyFetch, Tay);  // TAYn
        Set(0xa9, Operand, Lda);  // LDAb
        Set(0xaa, DummyFetch, Tax);  // TAXn
        Set(0xab, Operand, Lxa);  // LXAb
        Set(0xac, AddrLo, AddrHi, ReadData, Ldy);  // LDYa
        Set(0xad, AddrLo, AddrHi, ReadData, Lda);  // LDAa
        Set(0xae, AddrLo, AddrHi, ReadData, Ldx);  // LDXa
        Set(0xaf, AddrLo, AddrHi, ReadData, Lax);  // LAXa

        Set(0xb0, Operand, Bcs, BranchFix);  // BCSr
        Set(0xb1, PtrLo, TargetLo, TargetHiYSkip, DummyRead, ReadData, Lda);  // LDAiy
        Set(0xb2, Jam);  // JAM
        Set(0xb3, PtrLo, TargetLo, TargetHiYSkip, DummyRead, ReadData, Lax);  // LAXiy
        Set(0xb4, AddrLoX, Idle, ReadData, Ldy);  // LDYzx
        Set(0xb5, AddrLoX, Idle, ReadData, Lda);  // LDAzx
        Set(0xb6, AddrLoY, Idle, ReadData, Ldx);  // LDXzy
        Set(0xb7, AddrLoY, Idle, ReadData, Lax);  // LAXzy
        Set(0xb8, DummyFetch, Clv);  // CLVn
        Set(0xb9, AddrLo, AddrHiYSkip, DummyRead, ReadData, Lda);  // LDAay
        Set(0xba, DummyFetch, Tsx);  // TSXn
        Set(0xbb, AddrLo, AddrHiYSkip, DummyRead, ReadData, Las);  // LASay
        Set(0xbc, AddrLo, AddrHiXSkip, DummyRead, ReadData, Ldy);  // LDYax
        Set(0xbd, AddrLo, AddrHiXSkip, DummyRead, ReadData, Lda);  // LDAax
        Set(0xbe, AddrLo, AddrHiYSkip, DummyRead, ReadData, Ldx);  // LDXay
        Set(0xbf, AddrLo, AddrHiYSkip, DummyRead, ReadData, Lax);  // LAXay

        Set(0xc0, Operand, Cpy);  // CPYb
        Set(0xc1, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Cmp);  // CMPix
        Set(0xc2, Operand);  // NOPb
        Set(0xc3, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Dcp, WriteData);  // DCPix
        Set(0xc4, AddrLo, ReadData, Cpy);  // CPYz
        Set(0xc5, AddrLo, ReadData, Cmp);  // CMPz
        Set(0xc6, AddrLo, ReadData, Dec, WriteData);  // DECz
        Set(0xc7, AddrLo, ReadData, Dcp, WriteData);  // DCPz
        Set(0xc8, DummyFetch, Iny);  // INYn
        Set(0xc9, Operand, Cmp);  // CMPb
        Set(0xca, DummyFetch, Dex);  // DEXn
        Set(0xcb, Operand, Sbx);  // SBXb
        Set(0xcc, AddrLo, AddrHi, ReadData, Cpy);  // CPYa
        Set(0xcd, AddrLo, AddrHi, ReadData, Cmp);  // CMPa
        Set(0xce, AddrLo, AddrHi, ReadData, Dec, WriteData);  // DECa
        Set(0xcf, AddrLo, AddrHi, ReadData, Dcp, WriteData);  // DCPa

        Set(0xd0, Operand, Bne, BranchFix);  // BNEr
        Set(0xd1, PtrLo, TargetLo, TargetHiYSkip, DummyRead, ReadData, Cmp);  // CMPiy
        Set(0xd2, Jam);  // JAM
        Set(0xd3, PtrLo, TargetLo, TargetHiY, DummyRead, ReadData, Dcp, WriteData);  // DCPiy
        Set(0xd4, AddrLoX, Idle, ReadData);  // NOPzx
        Set(0xd5, AddrLoX, Idle, ReadData, Cmp);  // CMPzx
        Set(0xd6, AddrLoX, Idle, ReadData, Dec, WriteData);  // DECzx
        Set(0xd7, AddrLoX, Idle, ReadData, Dcp, WriteData);  // DCPzx
        Set(0xd8, DummyFetch, Cld);  // CLDn
        Set(0xd9, AddrLo, AddrHiYSkip, DummyRead, ReadData, Cmp);  // CMPay
        Set(0xda, DummyFetch);  // NOPn
        Set(0xdb, AddrLo, AddrHiY, DummyRead, ReadData, Dcp, WriteData);  // DCPay
        Set(0xdc, AddrLo, AddrHiXSkip, DummyRead, ReadData);  // NOPax
        Set(0xdd, AddrLo, AddrHiXSkip, DummyRead, ReadData, Cmp);  // CMPax
        Set(0xde, AddrLo, AddrHiX, DummyRead, ReadData, Dec, WriteData);  // DECax
        Set(0xdf, AddrLo, AddrHiX, DummyRead, ReadData, Dcp, WriteData);  // DCPax

        Set(0xe0, Operand, Cpx);  // CPXb
        Set(0xe1, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Sbc);  // SBCix
        Set(0xe2, Operand);  // NOPb
        Set(0xe3, PtrLo, IndexPtrX, TargetLo, TargetHi, ReadData, Isb, WriteData);  // ISBix
        Set(0xe4, AddrLo, ReadData, Cpx);  // CPXz
        Set(0xe5, AddrLo, ReadData, Sbc);  // SBCz
        Set(0xe6, AddrLo, ReadData, Inc, WriteData);  // INCz
        Set(0xe7, AddrLo, ReadData, Isb, WriteData);  // ISBz
        Set(0xe8, DummyFetch, Inx);  // INXn
        Set(0xe9, Operand, Sbc);  // SBCb
        Set(0xea, DummyFetch);  // NOPn
        Set(0xeb, Operand, Sbc);  // SBCb
        Set(0xec, AddrLo, AddrHi, ReadData, Cpx);  // CPXa
        Set(0xed, AddrLo, AddrHi, ReadData, Sbc);  // SBCa
        Set(0xee, AddrLo, AddrHi, ReadData, Inc, WriteData);  // INCa
        Set(0xef, AddrLo, AddrHi, ReadData, Isb, WriteData);  // ISBa

        Set(0xf0, Operand, Beq, BranchFix);  // BEQr
        Set(0xf1, PtrLo, TargetLo, TargetHiYSkip, DummyRead, ReadData, Sbc);  // SBCiy
        Set(0xf2, Jam);  // JAM
        Set(0xf3, PtrLo, TargetLo, TargetHiY, DummyRead, ReadData, Isb, WriteData);  // ISBiy
        Set(0xf4, AddrLoX, Idle, ReadData);  // NOPzx
        Set(0xf5, AddrLoX, Idle, ReadData, Sbc);  // SBCzx
        Set(0xf6, AddrLoX, Idle, ReadData, Inc, WriteData);  // INCzx
        Set(0xf7, AddrLoX, Idle, ReadData, Isb, WriteData);  // ISBzx
        Set(0xf8, DummyFetch, Sed);  // SEDn
        Set(0xf9, AddrLo, AddrHiYSkip, DummyRead, ReadData, Sbc);  // SBCay
        Set(0xfa, DummyFetch);  // NOPn
        Set(0xfb, AddrLo, AddrHiY, DummyRead, ReadData, Isb, WriteData);  // ISBay
        Set(0xfc, AddrLo, AddrHiXSkip, DummyRead, ReadData);  // NOPax
        Set(0xfd, AddrLo, AddrHiXSkip, DummyRead, ReadData, Sbc);  // SBCax
        Set(0xfe, AddrLo, AddrHiX, DummyRead, ReadData, Inc, WriteData);  // INCax
        Set(0xff, AddrLo, AddrHiX, DummyRead, ReadData, Isb, WriteData);  // ISBax

        return table;
    }
}
