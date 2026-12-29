// SPDX-License-Identifier: GPL-2.0-or-later
// Private local audio comparison. Only measurements go to the journal.
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SidPlayFp;

namespace Checks;

internal sealed class HvscOracle(string executable, string[] roms, int timeout, int budget) : IDisposable
{
    private Process? process;
    private BinaryReader reader = null!;
    private BinaryWriter writer = null!;
    private readonly byte[] buffer = new byte[16384];
    private readonly Lock sync = new();
    private int serial;
    private bool expired;
    internal sealed record Measurement(string Outcome, int Song, int Blocks, long Frames, long Values,
        int Chips, bool Fm, int Peak, string? Detail = null);

    private void Open()
    {
        if (process != null) return;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        foreach (var rom in roms) start.ArgumentList.Add(rom);
        process = Process.Start(start) ?? throw new IOException("Cannot start native player.");
        reader = new BinaryReader(new BufferedStream(process.StandardOutput.BaseStream, 65536));
        writer = new BinaryWriter(new BufferedStream(process.StandardInput.BaseStream, 65536));
    }

    private void Close()
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited) process.Kill();
            process.WaitForExit(3000);
        }
        finally
        {
            reader.Dispose();
            try { writer.Dispose(); } catch (IOException) { }
            process.Dispose();
            process = null;
        }
    }

    public void Dispose() { lock (sync) Close(); }

    private string Message()
    {
        uint length = reader.ReadUInt32();
        if (length > buffer.Length) throw new InvalidDataException("Invalid reference error length.");
        reader.BaseStream.ReadExactly(buffer.AsSpan(0, (int)length));
        return Encoding.UTF8.GetString(buffer, 0, (int)length);
    }

    private sealed class Difference(string message) : Exception(message);

    private static void Equal(string what, long actual, long expected)
    {
        if (actual != expected) throw new Difference($"{what} C#={actual} C++={expected}");
    }

    private void Compare(ReadOnlySpan<short> samples, int index, long frame)
    {
        var bytes = MemoryMarshal.AsBytes(samples);
        Span<byte> expected = buffer.AsSpan(0, bytes.Length);
        reader.BaseStream.ReadExactly(expected);
        if (bytes.SequenceEqual(expected)) return;
        int offset = bytes.CommonPrefixLength(expected) / 2;
        int channels = index == -2 ? 2 : 1;
        string label = index switch { -2 => "Mix", -1 => "FM", _ => $"SID{index}" };
        Equal($"{label} frame={frame + offset / channels} channel={offset % channels}",
            samples[offset], BinaryPrimitives.ReadInt16LittleEndian(expected[(offset * 2)..]));
    }

    internal Measurement Compare(byte[] data, int requested, PlaybackOptions options, uint target)
    {
        int blocks = 0, chips = 0, song = requested, peak = 0;
        bool fm = false;
        long frames = 0, values = 0;
        Measurement Result(string status, string? reason = null) =>
            new(status, song, blocks, frames, values, chips, fm, peak, reason);

        int request;
        lock (sync) { Open(); request = ++serial; expired = false; }
        using var timer = new Timer(_ =>
        {
            lock (sync)
            {
                if (serial != request || process == null) return;
                expired = true;
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
            }
        }, null, TimeSpan.FromSeconds(timeout), Timeout.InfiniteTimeSpan);
        bool complete = false;
        try
        {
            writer.Write(data.Length);
            writer.Write(data);
            writer.Write(requested);
            writer.Write((int)options.Engine);
            writer.Write(target);
            writer.Write(budget);
            writer.Flush();

            using var player = new SidPlayer();
            string? managedError = null;
            try
            {
                var tune = SidTune.Parse(data);
                if (!player.Configure(options) || !player.Load(tune, requested))
                    managedError = player.Error;
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
            {
                managedError = ex.Message;
            }

            uint status = reader.ReadUInt32();
            uint nativeChips = reader.ReadUInt32(), nativeFm = reader.ReadUInt32(), nativeSong = reader.ReadUInt32();
            if (status != 0 || managedError != null)
            {
                string? nativeError = status != 0 ? Message() : null;
                complete = status != 0;
                return Result(status != 0 && managedError != null ? "BothRejected" : "Mismatch",
                    $"Load C#={managedError ?? "ok"} C++={nativeError ?? "ok"} status={status}");
            }

            song = player.Song;
            chips = player.ChipCount;
            fm = player.InstalledOpl;
            Equal("Song", song, nativeSong);
            if (requested > 0 && song != requested)
                return Result("Error", $"Requested song {requested} out of range.");
            Equal("Chips", chips, nativeChips);
            Equal("FM", fm ? 1 : 0, nativeFm);

            bool timed = (target & 0x80000000u) != 0;
            while (timed ? frames < (target & 0x7fffffffu) : blocks < target)
            {
                bool playing = player.TryPlay(budget, out int n);
                int expected = reader.ReadUInt16();
                if (expected == 0xffff || !playing)
                {
                    string? nativeError = expected == 0xffff ? Message() : null;
                    complete = nativeError != null;
                    return Result(!playing && nativeError != null && nativeError == player.Error ? "BothHalted" : "Mismatch",
                        $"Play C#={(playing ? "ok" : player.Error)} C++={nativeError ?? "ok"}");
                }
                Equal("Frames", n, expected);
                Equal("CIA1 timer A", player.Cia1TimerA, reader.ReadUInt16());
                for (int chip = 0; chip < chips; ++chip)
                {
                    var registers = player.GetSidStatus(chip);
                    var other = buffer.AsSpan(0, 32);
                    reader.BaseStream.ReadExactly(other);
                    int offset = registers.CommonPrefixLength(other);
                    if (offset != 32) Equal($"SID{chip} register={offset}", registers[offset], other[offset]);
                    var raw = player.GetChipSamples(chip);
                    Equal("SID sample count", raw.Length, n);
                    Compare(raw, chip, frames);
                }
                if (fm)
                {
                    Equal("FM sample count", player.OplSamples.Length, n);
                    Compare(player.OplSamples, -1, frames);
                }
                Equal("Stereo sample count", player.MixedSamples.Length, 2 * n);
                Compare(player.MixedSamples, -2, frames);
                foreach (short sample in player.MixedSamples) peak = Math.Max(peak, Math.Abs((int)sample));
                values += (long)n * (chips + 2 + (fm ? 1 : 0));
                frames += n;
                blocks++;
            }
            complete = true;
            return frames == 0 ? Result("Error", "No PCM frames in the selected window.") : Result("Match");
        }
        catch (Difference ex) { return Result("Mismatch", ex.Message); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (sync) return Result(expired ? "Timeout" : "Error", $"{ex.GetType().Name} {ex.Message}");
        }
        finally
        {
            lock (sync)
            {
                serial++;
                if (!complete || expired) Close();
            }
        }
    }
}
