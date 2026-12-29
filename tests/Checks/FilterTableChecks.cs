// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;
using System.Diagnostics;
using ReSidFp;

namespace Checks;

internal static class FilterTableChecks
{
    internal static void Run(string oracle)
    {
        var start = new ProcessStartInfo(Path.GetFullPath(oracle), "--filters")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(start) ?? throw new IOException("Cannot start filter oracle.");
        using Stream input = process.StandardOutput.BaseStream;
        var buffer = new byte[16384];
        int total = 0, mismatches = 0;
        var first = new List<string>();
        var mos = new FilterModelConfig6581();
        CheckModel("6581", mos);
        CheckModel("8580", new FilterModelConfig8580());
        Compare("6581 cutoff at 0.5", mos.GetDac(0.5));

        if (input.ReadByte() != -1)
            throw new InvalidDataException("Unexpected trailing bytes from filter oracle.");
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Filter oracle exited with {process.ExitCode}.");
        if (mismatches != 0)
            throw new InvalidOperationException($"Filter mismatches: {mismatches}/{total}. {string.Join(" | ", first)}");
        Console.WriteLine($"Filter tables: {total} identical 16-bit entries.");

        void CheckModel(string name, FilterModelConfig model)
        {
            Compare(name + " mixer", model.Mixer);
            Compare(name + " summer", model.Summer);
            Compare(name + " resonance", model.Resonance);
            Compare(name + " volume", model.Volume);
            var reverse = new ushort[1 << 16];
            for (int i = 0; i < reverse.Length; ++i)
                reverse[i] = model.GetOpampRev(i);
            Compare(name + " reverse op-amp", reverse);
        }

        void Compare(string name, ReadOnlySpan<ushort> table)
        {
            for (int offset = 0; offset < table.Length;)
            {
                int count = Math.Min(table.Length - offset, buffer.Length / 2);
                input.ReadExactly(buffer, 0, count * 2);
                for (int i = 0; i < count; ++i)
                {
                    ushort expected = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(i * 2));
                    ushort actual = table[offset + i];
                    if (expected == actual) continue;
                    if (++mismatches <= 5)
                        first.Add($"{name}[{offset + i}] C++ {expected}, C# {actual}");
                }
                offset += count;
            }
            total += table.Length;
        }
    }
}
