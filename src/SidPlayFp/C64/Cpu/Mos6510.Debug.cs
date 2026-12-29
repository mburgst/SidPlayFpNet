// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2000 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0 src/c64/CPU/mos6510debug.cpp,
// mos6510.cpp, mos6510.h and opcodes.h.
using System.Globalization;

namespace SidPlayFp.C64;

internal sealed partial class Mos6510
{
    private CpuTrace? trace;

    internal void Debug(TextWriter? output) => trace = output == null ? null : new CpuTrace(output);

    private sealed class CpuTrace(TextWriter output)
    {
        private const string Separator = "****************************************************\n";
        internal int Start;
        internal ushort Operand;

        internal void EndInterrupt() => output.Write(Separator + "\n");

        internal void Dump(Mos6510 cpu, bool interrupt)
        {
            string time = unchecked((int)cpu.scheduler.GetTime(Phase.Phi2)).ToString(CultureInfo.InvariantCulture);
            output.Write($" PC  I  A  X  Y  SP  DR PR NV-BDIZC  Instruction ({time})\n");
            output.Write($"{Math.Max(0, Start):x4} {(cpu.irqAsserted ? 't' : 'f')} {cpu.a:x2} {cpu.x:x2} {cpu.y:x2} 01{cpu.sp:x2} ");

            // These are actual reads. A self-modifying program may have changed
            // the opcode, so the trace need not match the opcode just executed.
            byte direction = cpu.bus.Read(0);
            byte port = cpu.bus.Read(1);
            int status = cpu.flags.Value | (cpu.hardwareInterrupt ? 0x20 : 0x30);
            int opcode = Start < 0 ? 0 : cpu.bus.Read((ushort)Start);
            output.Write($"{direction:x2} {port:x2} {status:b8}  {opcode:x2} ");
            WriteInstruction(opcode, cpu.address, cpu.data);
            output.Write("\n\n");
            output.Flush();

            if (interrupt)
            {
                output.Write($"{Separator} interrupt ({time})\n{Separator}");
                Start = -1;
            }
            else Start = cpu.pc;
        }

        private void WriteInstruction(int opcode, ushort address, byte data)
        {
            ReadOnlySpan<char> code = Names[opcode];
            ReadOnlySpan<char> mode = code[4..];
            byte low = (byte)Operand;
            // The raw byte column uses the data latch for immediate/relative
            // instructions. The disassembly always uses the captured operand.
            output.Write(mode switch
            {
                "" or "n" => "      ",
                "b" or "r" => $"{data:x2}    ",
                "a" or "ax" or "ay" or "w" or "i" => $"{low:x2} {Operand >> 8:x2} ",
                _ => $"{low:x2}    "
            });
            output.Write(code);
            output.Write(mode switch
            {
                "n" => "  A",
                "b" => $"  #{low:x2}",
                "r" => $"  #{low:x2} [{address:x4}]",
                "i" => $"  ({Operand:x4}) [{address:x4}]",
                "w" or "a" => $"  {Operand:x4}",
                "z" => $"  {low:x2}",
                "zx" => $" {low:x2},X [{address:x4}]",
                "zy" => $" {low:x2},Y [{address:x4}]",
                "ax" => $" {Operand:x4},X [{address:x4}]",
                "ay" => $" {Operand:x4},Y [{address:x4}]",
                "ix" => $" ({low:x2},X) [{address:x4}]",
                "iy" => $" ({low:x2}),Y [{address:x4}]",
                _ => string.Empty
            });
            // SHS is the one store for which mos6510debug.cpp prints the data latch.
            if (mode is "n" or "" or "b" or "r" or "i" or "w" ||
                code[1..4] is "SAX" or "STA" or "STX" or "STY" or "NOP" or "SHA" or "SHX" or "SHY")
                return;
            if (mode is "a" or "z") output.Write(' ');
            output.Write($"{{{data:x2}}}");
        }

        // Expanded opcodes.h in byte order. The first four characters are
        // mos6510debug.cpp's mnemonic, including its unofficial opcode marker.
        // The remaining suffix identifies the addressing mode.
        private static readonly string[] Names =
        [
            " BRK", " ORAix", "*HLT", "*SLOix", "*NOPz", " ORAz", " ASLz", "*SLOz",
            " PHP", " ORAb", " ASLn", "*ANCb", "*NOPa", " ORAa", " ASLa", "*SLOa",
            " BPLr", " ORAiy", "*HLT", "*SLOiy", "*NOPzx", " ORAzx", " ASLzx", "*SLOzx",
            " CLC", " ORAay", "*NOP", "*SLOay", "*NOPax", " ORAax", " ASLax", "*SLOax",
            " JSRw", " ANDix", "*HLT", "*RLAix", " BITz", " ANDz", " ROLz", "*RLAz",
            " PLP", " ANDb", " ROLn", "*ANCb", " BITa", " ANDa", " ROLa", "*RLAa",
            " BMIr", " ANDiy", "*HLT", "*RLAiy", "*NOPzx", " ANDzx", " ROLzx", "*RLAzx",
            " SEC", " ANDay", "*NOP", "*RLAay", "*NOPax", " ANDax", " ROLax", "*RLAax",
            " RTI", " EORix", "*HLT", "*SREix", "*NOPz", " EORz", " LSRz", "*SREz",
            " PHA", " EORb", " LSRn", "*ASRb", " JMPw", " EORa", " LSRa", "*SREa",
            " BVCr", " EORiy", "*HLT", "*SREiy", "*NOPzx", " EORzx", " LSRzx", "*SREzx",
            " CLI", " EORay", "*NOP", "*SREay", "*NOPax", " EORax", " LSRax", "*SREax",
            " RTS", " ADCix", "*HLT", "*RRAix", "*NOPz", " ADCz", " RORz", "*RRAz",
            " PLA", " ADCb", " RORn", "*ARRb", " JMPi", " ADCa", " RORa", "*RRAa",
            " BVSr", " ADCiy", "*HLT", "*RRAiy", "*NOPzx", " ADCzx", " RORzx", "*RRAzx",
            " SEI", " ADCay", "*NOP", "*RRAay", "*NOPax", " ADCax", " RORax", "*RRAax",
            "*NOPb", " STAix", "*NOPb", "*SAXix", " STYz", " STAz", " STXz", "*SAXz",
            " DEY", "*NOPb", " TXA", "*ANEb", " STYa", " STAa", " STXa", "*SAXa",
            " BCCr", " STAiy", "*HLT", "*SHAiy", " STYzx", " STAzx", " STXzy", "*SAXzy",
            " TYA", " STAay", " TXS", "*SHSay", "*SHYax", " STAax", "*SHXay", "*SHAay",
            " LDYb", " LDAix", " LDXb", "*LAXix", " LDYz", " LDAz", " LDXz", "*LAXz",
            " TAY", " LDAb", " TAX", "*LXAb", " LDYa", " LDAa", " LDXa", "*LAXa",
            " BCSr", " LDAiy", "*HLT", "*LAXiy", " LDYzx", " LDAzx", " LDXzy", "*LAXzy",
            " CLV", " LDAay", " TSX", "*LASay", " LDYax", " LDAax", " LDXay", "*LAXay",
            " CPYb", " CMPix", "*NOPb", "*DCPix", " CPYz", " CMPz", " DECz", "*DCPz",
            " INY", " CMPb", " DEX", "*SBXb", " CPYa", " CMPa", " DECa", "*DCPa",
            " BNEr", " CMPiy", "*HLT", "*DCPiy", "*NOPzx", " CMPzx", " DECzx", "*DCPzx",
            " CLD", " CMPay", "*NOP", "*DCPay", "*NOPax", " CMPax", " DECax", "*DCPax",
            " CPXb", " SBCix", "*NOPb", "*ISBix", " CPXz", " SBCz", " INCz", "*ISBz",
            " INX", " SBCb", " NOP", "*SBCb", " CPXa", " SBCa", " INCa", "*ISBa",
            " BEQr", " SBCiy", "*HLT", "*ISBiy", "*NOPzx", " SBCzx", " INCzx", "*ISBzx",
            " SED", " SBCay", "*NOP", "*ISBay", "*NOPax", " SBCax", " INCax", "*ISBax",
        ];
    }
}
