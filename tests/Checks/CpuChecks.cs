// SPDX-License-Identifier: GPL-2.0-or-later
// 2026-12-29: C# port of libsidplayfp 3.3.0 tests/TestMos6510.cpp and additional checks.
// Copyright (C) 2020 Leandro Nini (upstream IRQ timing tests)

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SidPlayFp.C64;

namespace Checks;

internal static class CpuChecks
{
    // SHA-256 of tools/cpu-reference.cpp stdout (UTF-8, LF), linked to the pinned C++ library.
    private const string Baseline = "E6C5B3B0616704F5412B5B8E10CE753FDEFA1B631658AD085DE808E4A45FFF98";
    private const string ArithmeticBaseline = "F695A60CA8A5AF7CF5A5074F9442BC23C42F20FA545637D035E6EEF0CB8CAFF5";

    internal static void Run() => Run(null);

    internal static void Run(string? reference)
    {
        InterruptTiming();
        Vectors();
        SelfJump();
        OpcodeTraces(reference);
        Arithmetic(reference);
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
