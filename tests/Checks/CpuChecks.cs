// SPDX-License-Identifier: GPL-2.0-or-later
// 2026-12-29: C# port of libsidplayfp 3.3.0 tests/TestMos6510.cpp and additional checks.
// Copyright (C) 2020 Leandro Nini (upstream IRQ timing tests)

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SidPlayFp;
using SidPlayFp.C64;

namespace Checks;

internal static class CpuChecks
{
    // SHA-256 of tools/cpu-reference.cpp stdout (UTF-8, LF), linked to the pinned C++ library.
    private const string Baseline = "E6C5B3B0616704F5412B5B8E10CE753FDEFA1B631658AD085DE808E4A45FFF98";
    private const string ArithmeticBaseline = "F695A60CA8A5AF7CF5A5074F9442BC23C42F20FA545637D035E6EEF0CB8CAFF5";
    private const string RelocationBaseline = "D1E5A4474EEACAEF9A1F745775CB7DA898CBE119F26EE4E8C2C070722C124D5B";

    internal static void Run() => Run(null);

    internal static void Run(string? reference)
    {
        InterruptTiming();
        Vectors();
        SelfJump();
        OpcodeTraces(reference);
        Arithmetic(reference);
        Relocation(reference);
        MemoryMap(reference);
    }

    private sealed class Fixture : ICpuBus
    {
        internal readonly EventScheduler Scheduler = new();
        internal readonly Mos6510 Cpu;
        internal readonly byte[] Memory;
        internal StringBuilder? Trace;

        internal Fixture(byte[] memory)
        {
            Memory = memory;
            Cpu = new Mos6510(Scheduler, this);
            Scheduler.Reset();
            Cpu.Reset();
        }

        public byte Read(ushort address)
        {
            Trace?.Append(" R").Append(address).Append('=').Append(Memory[address]);
            return Memory[address];
        }

        public void Write(ushort address, byte value)
        {
            Trace?.Append(" W").Append(address).Append('=').Append(value);
            Memory[address] = value;
        }

        internal void Step(int count)
        {
            for (int i = 0; i < count; i++)
                Scheduler.Clock();
        }

        internal void Stall()
        {
            Cpu.SetRdy(false);
            Scheduler.Clock();
            Cpu.SetRdy(true);
        }

        internal void ExpectOpcode(int opcode, string label)
        {
            Equal(opcode << 3, Cpu.CycleCount, label);
        }
    }

    private static Fixture Program(params byte[] bytes)
    {
        var memory = new byte[65536];
        memory[0xfffd] = 0x10;
        Array.Fill(memory, (byte)0xea, 0x1000, 256);
        bytes.CopyTo(memory, 0x1000);
        return new Fixture(memory);
    }

    private static void Equal(long expected, long actual, string label)
    {
        if (expected != actual)
            throw new InvalidOperationException($"{label}: expected {expected:x}, got {actual:x}.");
    }

    private static void InterruptTiming()
    {
        const byte cli = 0x58, sei = 0x78, nop = 0xea, brk = 0x00, php = 0x08, plp = 0x28;
        var test = Program(cli, nop);
        test.Step(2);
        test.Cpu.TriggerIrq();
        test.Step(3);
        test.ExpectOpcode(brk, "IRQ on NOP");

        foreach (bool stall in new[] { false, true })
        {
            test = Program(sei, cli, nop);
            test.Step(2);
            test.Cpu.TriggerIrq();
            test.Step(1);
            if (stall)
                test.Stall();
            test.Step(2);
            if (!stall)
            {
                test.ExpectOpcode(nop, "CLI interrupt delay");
                test.Step(2);
            }
            test.ExpectOpcode(brk, "IRQ after CLI");

            test = Program(cli, sei, nop);
            test.Step(2);
            test.Cpu.TriggerIrq();
            test.Step(1);
            if (stall)
                test.Stall();
            test.Step(2);
            test.ExpectOpcode(brk, "IRQ sampled before SEI");

            foreach (bool restoreI in new[] { false, true })
            {
                test = restoreI ? Program(sei, php, cli, plp, nop) : Program(cli, php, sei, plp, nop);
                test.Step(7);
                test.Cpu.TriggerIrq();
                test.Step(3);
                if (stall)
                    test.Stall();
                test.Step(2);
                if (!restoreI)
                {
                    test.ExpectOpcode(nop, "PLP interrupt delay");
                    test.Step(2);
                }
                test.ExpectOpcode(brk, "IRQ after PLP");
            }
        }

        test = Program(cli, sei, nop);
        test.Step(3);
        test.Cpu.TriggerIrq();
        test.Stall();
        test.Step(2);
        test.ExpectOpcode(nop, "late IRQ blocked by stalled SEI");

        test = Program(nop);
        test.Step(1);
        test.Cpu.TriggerIrq();
        test.Cpu.ClearIrq();
        test.Step(12);
        Equal(0xff, test.Cpu.StackPointer, "cancelled IRQ");
    }

    private static void Vectors()
    {
        var test = Program(0x78); // SEI
        Equal(0x2f, test.Memory[0], "processor port direction");
        Equal(0x37, test.Memory[1], "processor port value");
        test.Memory[0xfffb] = 0x32;
        test.Memory[0x3200] = 0x40; // RTI
        test.Step(3);
        test.Cpu.TriggerNmi();
        test.Step(4);
        test.ExpectOpcode(0, "NMI ignores I");
        test.Step(6);
        Equal(0x3200, test.Cpu.ProgramCounter, "NMI vector");
        Equal(0x10, test.Memory[0x1ff], "saved PC high");
        Equal(3, test.Memory[0x1fe], "saved PC low");
        Equal(0x24, test.Memory[0x1fd], "hardware interrupt status");
        test.Step(7);
        Equal(0x1004, test.Cpu.ProgramCounter, "RTI resumes interrupted program");

        test.Memory[0xfffc] = 0x67;
        test.Memory[0xfffd] = 0x45;
        test.Cpu.TriggerReset();
        test.Step(6);
        Equal(0x4567, test.Cpu.ProgramCounter, "reset vector");
    }

    private static void SelfJump()
    {
        var test = Program(0x4c, 0x00, 0x10);
        Equal(3001, test.Scheduler.Clock(3001), "JMP batch");
        Equal(3000, test.Scheduler.GetTime(Phase.Phi2), "JMP clock");
        test.ExpectOpcode(0x4c, "JMP opcode");
        Equal(0x1001, test.Cpu.ProgramCounter, "JMP operand address");

        test = Program(0x4c, 0x00, 0x10);
        bool fired = false;
        test.Scheduler.Schedule(new ScheduledEvent(() => fired = true), 5, Phase.Phi1);
        Equal(5, test.Scheduler.Clock(301), "JMP respects the next peripheral event");
        test.Scheduler.Clock();
        if (!fired)
            throw new InvalidOperationException("CPU skipped a peripheral event.");
    }

    private static void OpcodeTraces(string? reference)
    {
        // Each case starts with six real instructions to initialize the registers and flags.
        ReadOnlySpan<byte> a = [0, 0x7f, 0x80, 0xff, 0x49, 0x50, 0x99, 0xe3];
        ReadOnlySpan<byte> x = [0, 1, 0x12, 0xff, 0x35, 0x91, 0x7f, 0xee];
        ReadOnlySpan<byte> y = [0, 0x7f, 0x80, 0xff, 0x11, 1, 0x21, 0xc0];
        ReadOnlySpan<byte> lo = [0x7f, 0xff, 1, 0x32, 0x50, 0xe1, 0x7f, 0xc0];
        ReadOnlySpan<byte> hi = [0x20, 0xff, 0x7f, 0xd0, 0x4b, 0x33, 0x12, 0x90];
        var trace = new StringBuilder();
        var seed = new byte[65536];
        var memory = new byte[65536];
        for (int mode = 0; mode < 8; mode++)
        {
            for (int i = 0; i < seed.Length; i++)
                seed[i] = (byte)(i * 29 + (i >> 8) * 19 + 0x71 + mode * 53);
            int start = (mode & 1) != 0 ? 0x3008 : 0x20ef;
            seed[0xfffc] = (byte)start;
            seed[0xfffd] = (byte)(start >> 8);
            seed[4] = (byte)(mode * 0x43);
            ReadOnlySpan<byte> prefix =
            [
                0xa2, x[mode], 0xa0, y[mode], 0xa9, a[mode], 0x24, 4,
                (byte)((mode & 1) != 0 ? 0x38 : 0x18), (byte)((mode & 2) != 0 ? 0xf8 : 0xd8),
                0, lo[mode], hi[mode]
            ];
            prefix.CopyTo(seed.AsSpan(start));
            for (int opcode = 0; opcode < 256; opcode++)
            {
                seed.CopyTo(memory, 0);
                memory[start + 10] = (byte)opcode;
                TraceInstruction(new Fixture(memory), mode, opcode, trace);
            }
        }

        string managed = trace.ToString();
        if (reference != null)
            CompareNative(reference, managed);
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(managed)));
        if (digest != Baseline)
            throw new InvalidOperationException($"6510 trace differs from the native baseline: {digest}");
        Console.WriteLine($"6510: 2048 opcode traces, {digest}");
    }

    private static void TraceInstruction(Fixture test, int mode, int opcode, StringBuilder trace)
    {
        Mos6510 cpu = test.Cpu;
        test.Step(13);
        test.Trace = trace;
        trace.Append(mode).Append(' ').Append(opcode);
        Tick();
        test.ExpectOpcode(opcode, "target opcode");
        if (mode == 6) cpu.TriggerIrq();
        if (mode == 7) cpu.TriggerNmi();
        try
        {
            for (int i = 0; i < 8; i++)
            {
                if (mode is 4 or 5)
                {
                    int before = cpu.CycleCount;
                    cpu.SetRdy(false);
                    Tick();
                    cpu.SetRdy(true);
                    if (cpu.CycleCount == before) Tick();
                }
                else Tick();
                if ((cpu.CycleCount & 7) == 0) break;
            }
        }
        catch (CpuHaltException halt)
        {
            Equal(opcode, halt.Opcode, "JAM opcode");
            Equal((mode & 1) != 0 ? 0x3012 : 0x20f9, halt.Address, "JAM address");
            trace.Append(" JAM");
        }
        trace.Append('\n');

        void Tick()
        {
            trace.Append(" |");
            test.Scheduler.Clock();
            trace.Append(" :").Append(cpu.CycleCount).Append(' ').Append(cpu.ProgramCounter)
                .Append(' ').Append(cpu.Accumulator).Append(' ').Append(cpu.X)
                .Append(' ').Append(cpu.Y).Append(' ').Append(cpu.StackPointer)
                .Append(' ').Append(cpu.Status);
        }
    }

    private static void Arithmetic(string? reference)
    {
        // All 8-bit inputs, including invalid BCD digits. Capture A and every
        // status latch after LDA, CLD/SED, CLC/SEC and the target instruction.
        var test = Program(0xa9, 0, 0, 0, 0, 0, 0xea);
        byte[] results = new byte[3 * 2 * 2 * 256 * 256 * 2];
        byte[]? native = reference == null ? null : NativeOutput(reference, "--arithmetic");
        if (native != null)
            Equal(results.Length, native.Length, "native arithmetic byte count");
        int index = 0;
        foreach (byte op in new byte[] { 0x69, 0xe9, 0x6b })
        foreach (byte decimalMode in new byte[] { 0xd8, 0xf8 })
        foreach (byte carry in new byte[] { 0x18, 0x38 })
        for (int a = 0; a < 256; a++)
        for (int value = 0; value < 256; value++)
        {
            test.Memory[0x1001] = (byte)a;
            test.Memory[0x1002] = decimalMode;
            test.Memory[0x1003] = carry;
            test.Memory[0x1004] = op;
            test.Memory[0x1005] = (byte)value;
            test.Scheduler.Reset();
            test.Cpu.Reset();
            test.Scheduler.Clock(9);
            results[index] = test.Cpu.Accumulator;
            results[index + 1] = test.Cpu.Status;
            if (native != null && (results[index] != native[index] || results[index + 1] != native[index + 1]))
                throw new InvalidOperationException($"6510 mismatch: op={op:x2}, D={decimalMode:x2}, C={carry:x2}, A={a:x2}, operand={value:x2}.");
            index += 2;
        }
        string digest = Convert.ToHexString(SHA256.HashData(results));
        if (digest != ArithmeticBaseline)
            throw new InvalidOperationException($"6510 arithmetic differs from the native baseline: {digest}");
        Console.WriteLine($"6510: {index / 2} ADC/SBC/ARR results, {digest}");
    }

    private static void MemoryMap(string? reference)
    {
        byte[] basic = new byte[8192], chars = new byte[4096];
        for (int i = 0; i < basic.Length; ++i) basic[i] = (byte)(i * 73 + 21);
        for (int i = 0; i < chars.Length; ++i) chars[i] = (byte)(i * 83 + 17);
        var machine = new C64Machine();
        machine.InitMemory(new PlaybackOptions { Engine = SidEngine.None, BasicRom = basic, CharacterRom = chars });
        using var output = new MemoryStream();
        for (int i = 0; i < 65536; ++i) output.WriteByte(machine.Read((ushort)i));

        machine.Write(0, 0x2f);
        for (int bank = 0; bank < 8; ++bank)
        {
            machine.Write(1, (byte)(0x30 | bank));
            for (int pass = 0; pass < 2; ++pass)
            {
                output.WriteByte(machine.Read(0));
                output.WriteByte(machine.Read(1));
                for (int addr = 0xa000; addr <= 0xffff; ++addr)
                {
                    if (addr is >= 0xd000 and < 0xd400 or >= 0xdc00 and < 0xde00) continue;
                    if (pass != 0) machine.Write((ushort)addr, (byte)(addr * 29 + bank * 19));
                    byte value = machine.Read((ushort)addr);
                    if (bank > 4 && addr is >= 0xd400 and < 0xd800)
                        Equal(0xff, value, "null SID bank");
                    output.WriteByte(value);
                }
            }
        }
        machine.SetBasic([]);
        machine.SetChargen([]);
        for (int pass = 0; pass < 2; ++pass)
        {
            if (pass != 0) machine.InitMemory(new PlaybackOptions { Engine = SidEngine.None });
            machine.Write(0, 0x2f);
            machine.Write(1, 0x33);
            for (int i = 0xa000; i < 0xc000; ++i) output.WriteByte(machine.Read((ushort)i));
            for (int i = 0xd000; i < 0xe000; ++i) output.WriteByte(machine.Read((ushort)i));
        }
        byte[] actual = output.ToArray();
        if (reference != null)
        {
            byte[] expected = NativeOutput(reference, "--memory");
            Equal(expected.Length, actual.Length, "MMU capture size");
            for (int i = 0; i < actual.Length; ++i)
                if (expected[i] != actual[i]) Equal(expected[i], actual[i], $"MMU capture byte {i}");
        }
        string digest = Convert.ToHexString(SHA256.HashData(actual));
        if (digest != "374C03520ACCAAB01D9B9E31FDAEF34B2C923B9EBAADE86823AC69D7B5610945")
            throw new InvalidOperationException($"MMU differs from the native baseline: {digest}");
        Console.WriteLine($"MMU: eight bank configurations, {actual.Length} bytes, {digest}");
    }

    private static void Relocation(string? reference)
    {
        using var output = new MemoryStream();
        void Emit(byte[] image, int address)
        {
            Span<byte> text = Reloc65.Relocate(image, (ushort)address);
            if (!image.AsSpan().Overlaps(text, out int start))
                throw new InvalidOperationException("Expected an in-place o65 text segment.");
            output.Write([(byte)start, (byte)(start >> 8), (byte)text.Length, (byte)(text.Length >> 8)]);
            output.Write(image);
        }

        for (int page = 4; page <= 255; ++page)
            Emit(PsidDriver.DriverObject.ToArray(), 256 * page - 10);

        // The shipping driver has neither data relocations nor exports. Exercise
        // both, with high-byte carries, long gaps, external and unmoved targets.
        byte[] fixture = new byte[300];
        ReadOnlySpan<byte> header = [1, 0, 0x6f, 0x36, 0x35, 0, 0, 0, 0x37, 0x80, 6, 1, 0, 4, 6, 0];
        header.CopyTo(fixture);
        ReadOnlySpan<byte> options = [3, 1, 2, 2, 3, 0];
        options.CopyTo(fixture.AsSpan(26));
        for (int i = 0; i < 268; ++i) fixture[32 + i] = (byte)(i * 29 + 187);
        fixture = [
            .. fixture, 1, 0, 0, 1,
            1, 0x82, 2, 0x42, 0xfa, 1, 0x22, 1, 0x83, 2, 0x20, 0, 0, 255, 1, 0x22, 0,
            1, 0x82, 2, 0x42, 1, 1, 0x22, 1, 0x45, 0xfa, 0,
            2, 0, 115, 116, 97, 114, 116, 0, 2, 0xf0, 0xff, 100, 0, 3, 9, 4
        ];
        foreach (int address in new[] { 0, 1, 0x8037, 0x803d, 0xff00, 0xffff })
            Emit(fixture.ToArray(), address);

        byte[] actual = output.ToArray();
        if (reference != null && !actual.AsSpan().SequenceEqual(NativeOutput(reference, "--reloc65")))
            throw new InvalidOperationException("o65 objects differ from the C++ relocator.");
        string digest = Convert.ToHexString(SHA256.HashData(actual));
        if (digest != RelocationBaseline)
            throw new InvalidOperationException($"o65 relocation differs from the native baseline: {digest}");
        Console.WriteLine($"o65: 258 relocated objects, {actual.Length} bytes, {digest}");

        // The native implementation assumes complete files. Reject truncated
        // inputs and invalid offsets before any out-of-range access in C#.
        for (int i = 0; i < fixture.Length; ++i)
            Invalid(fixture[..i]);
        foreach ((int index, byte value) in new (int, byte)[] { (0, 0), (7, 0x40), (7, 0x20), (10, 4), (319, 0x82) })
        {
            byte[] broken = fixture.ToArray();
            broken[index] = value;
            Invalid(broken);
        }
        static void Invalid(byte[] image)
        {
            try { Reloc65.Relocate(image, 0x400); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Malformed o65 object accepted.");
        }
    }

    private static byte[] NativeOutput(string path, string arguments)
    {
        var info = new ProcessStartInfo(Path.GetFullPath(path), arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        using var native = Process.Start(info) ?? throw new IOException("Cannot start 6510 reference.");
        using var output = new MemoryStream();
        native.StandardOutput.BaseStream.CopyTo(output);
        native.WaitForExit();
        if (native.ExitCode != 0)
            throw new InvalidOperationException($"6510 reference exited with {native.ExitCode}.");
        return output.ToArray();
    }

    private static void CompareNative(string path, string actual)
    {
        string expected = Encoding.UTF8.GetString(NativeOutput(path, "")).ReplaceLineEndings("\n");
        if (actual == expected)
            return;
        using var managedLines = new StringReader(actual);
        using var nativeLines = new StringReader(expected);
        for (int line = 1; ; line++)
        {
            string? managed = managedLines.ReadLine(), cpp = nativeLines.ReadLine();
            if (managed != cpp || managed is null)
                throw new InvalidOperationException($"6510 trace #{line}: C++ [{cpp}], C# [{managed}].");
        }
    }
}
