// SPDX-License-Identifier: GPL-2.0-only
// Recording transports only. No driver loading, hardware or USB enumeration.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SidPlayFp;
using SidPlayFp.C64;

namespace Checks;

internal static class HardwareChecks
{
    internal static void Run() => Run(null);

    internal static void Run(string? exe)
    {
        var trace = new List<string>();
        ExSid(trace, false);
        ExSid(trace, true);
        UsbSid(trace, false);
        UsbSid(trace, true);
        string managed = string.Join('\n', trace) + "\n";
        string expected = exe is null ? managed : Native(exe);
        if (managed != expected)
        {
            int offset = managed.AsSpan().CommonPrefixLength(expected);
            int line = managed.AsSpan(0, offset).Count('\n');
            throw new InvalidOperationException($"Hardware trace line {line + 1}: " +
                $"got {trace.ElementAtOrDefault(line)}, expected {expected.Split('\n').ElementAtOrDefault(line)}.");
        }
        // SHA-256 of tools/hardware-reference.cpp's LF-normalized stdout.
        const string baseline = "A5F1D00FFFEA21FEB3ED4743EDB612CE1D0F017D37C710ECD33B69C076B10A10";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(expected)));
        Check(hash == baseline, $"Hardware trace {hash}, {trace.Count} lines, expected {baseline}.");
        ReleaseAfterTransportFailure();
        BoardSelection();
        Timing();
        ThroughPlayer();
        Console.WriteLine($"Hardware: {trace.Count} matching transport events.");
    }

    private static void ThroughPlayer()
    {
        var commands = new List<string>();
        var port = new Recorder(commands);
        using var ex = new ExSidBuilder(() => new Recorder(commands));
        using var usb = new UsbSidBuilder(port, "USBSID", port);
        using var player = new SidPlayer();
        var tune = SidTune.Parse(PlayerFiles.Make(3, chips: 2));
        foreach (var builder in new SidBuilder[] { ex, usb })
        {
            commands.Clear();
            Check(player.Configure(new PlaybackOptions { Builder = builder }) && player.Load(tune), player.Error);
            Check(player.ChipCount == 2 && builder.UsedDevices == 2, "Wrong number of attached hardware devices.");
            for (int pass = 0; pass < 2; ++pass)
            {
                if (pass == 1) Check(player.Reset(), player.Error);
                int before = commands.Count;
                for (int i = 0; i < 5; i++)
                    Check(player.Play(8000) == 0 && player.MixedSamples.IsEmpty, "External player produced PCM.");
                Check(player.TimeMs != 0 && player.GetSidStatus(1)[4] == 0x21 &&
                    commands.Skip(before).Any(line => line.StartsWith("write ", StringComparison.Ordinal)),
                    "Guest writes did not reach both external SID slots.");
            }
            player.Unload();
            Check(builder.UsedDevices == 0, "Hardware remained locked after unload.");
        }
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    private static SidDevice Attach(SidBuilder builder, EventScheduler scheduler, double hz, bool newer = false)
    {
        var model = newer ? SidModel.Mos8580 : SidModel.Mos6581;
        var chip = new SidChip(0xd400, model, SidPan.Center);
        var sid = builder.Lock(builder.UsedDevices, chip, model, hz, new PlaybackOptions(), scheduler);
        sid.Reset();
        Check(sid.Samples.IsEmpty, "A hardware builder returned PCM.");
        return sid;
    }

    private static void Advance(EventScheduler scheduler, long target)
    {
        var marker = new ScheduledEvent(() => { });
        scheduler.Schedule(marker, target - scheduler.GetTime(Phase.Phi1), Phase.Phi1);
        while (scheduler.IsPending(marker)) scheduler.Clock();
    }

    private static void ExSid(List<string> trace, bool newer)
    {
        var scheduler = new EventScheduler();
        using var builder = new ExSidBuilder(() =>
        {
            trace.Add("open");
            return new Recorder(trace);
        });
        var sid = Attach(builder, scheduler, newer ? 1_000_000 : 985_248, newer);
        sid.Write(3, 0x1e, 0x5c);
        foreach (byte reg in new byte[] { 0, 0x1b, 3 }) trace.Add($"bus {sid.Read(3, reg)}");
        sid.Mute(0, true);
        sid.Write(65535, 4, 0xff);
        trace.Add($"bus {sid.Read(65535, 0x1c)}");
        sid.Filter(false);
        sid.Mute(3, true);
        sid.Write(196607, 0x17, 0xab);
        sid.Write(196607, 0x18, 0x70);
        Check(sid.Registers[4] == 0xff && sid.Registers[0x18] == 0x70, "Muted writes lost raw bus state.");
        trace.Add($"bus {sid.Read(196607, 0x1b)}");
        sid.Flush(262143);
        builder.Flush();
        sid.Reset();
        foreach (byte reg in new byte[] { 0x19, 0x1b }) trace.Add($"bus {sid.Read(0, reg)}");
        builder.Unlock(sid);
    }

    private static void UsbSid(List<string> trace, bool multiple)
    {
        var scheduler = new EventScheduler();
        var port = new Recorder(trace);
        using var builder = new UsbSidBuilder(port, "USBSID", port);
        if (multiple) builder.Boards("B", "A");
        SidDevice Add() => Attach(builder, scheduler, multiple ? 1_022_729.6 : 985_248.5);
        var first = Add();
        var second = Add();
        var third = Add();
        var fourth = multiple ? null : Add();
        Advance(scheduler, 100);
        first.Write(100, 1, 17);
        third.Write(100, 2, 18);
        second.Write(101, 3, 19);
        fourth?.Write(103, 4, 20);
        builder.Filter(false);
        second.Mute(3, true);
        second.Write(109, 0x17, 0xaf);
        second.Write(109, 0x18, 0xd0);
        second.Write(109, 0x1f, 0x65);
        trace.Add($"bus {second.Read(109, 0x1b)}");
        Advance(scheduler, 69999);
        second.Write(69999, 5, 21);
        builder.Unlock(first);
        Advance(scheduler, 87000); // The second device takes over pacing.
        third.Write(87000, 6, 22);
        var replacement = Add();
        Advance(scheduler, 87123);
        replacement.Write(87123, 7, 23);
        builder.Flush();
        Advance(scheduler, 100000);
        builder.Unlock(replacement);
        builder.Unlock(second);
        builder.Unlock(third);
        if (fourth != null) builder.Unlock(fourth);
    }

    private static void ReleaseAfterTransportFailure()
    {
        var trace = new List<string>();
        var ports = new List<Recorder>();
        using var builder = new ExSidBuilder(() =>
        {
            var port = new Recorder(trace);
            ports.Add(port);
            return port;
        });
        var scheduler = new EventScheduler();
        var first = Attach(builder, scheduler, 985248);
        var second = Attach(builder, scheduler, 985248);
        ports[0].FailMute = true;
        try { builder.UnlockAll([first, second]); }
        catch (InvalidOperationException ex) when (ex.InnerException is IOException)
        {
            Check(builder.UsedDevices == 0 && trace.Count(s => s == "close") == 2,
                "A failed mute leaked an exSID connection.");
            return;
        }
        throw new InvalidOperationException("Lost exSID release failure.");
    }

    private static void BoardSelection()
    {
        var trace = new List<string>();
        var port = new Recorder(trace);
        var scheduler = new EventScheduler();
        using var builder = new UsbSidBuilder(port, "USBSID", port);
        Check(builder.ListBoards().SequenceEqual(["A", "B"]) && trace.Count == 0, "Enumeration opened a board.");

        void Reject(string reason, params string[] serials)
        {
            builder.Boards(serials);
            try { Attach(builder, scheduler, 985248); }
            catch (InvalidOperationException ex) when (ex.Message.Contains(reason, StringComparison.Ordinal))
            {
                Check(ex.Message == builder.Error, "Lost builder diagnostic.");
                return;
            }
            throw new InvalidOperationException("Failed to reject " + reason);
        }

        Reject("empty board serial", "");
        Reject("listed twice", "B", "B");
        Reject("none of the requested", "absent");
        Reject("not found or busy", "B", "absent");
        Check(trace[^1] == "close" && builder.UsedDevices == 0, "Partial open leaked a board.");
        builder.Boards("A");
        for (int i = 0; i < 4; i++) Attach(builder, scheduler, 985248);
        Reject("all 4 SIDs in use", "B");
        builder.Remove();
        Check(builder.UsedDevices == 0, "Device removal failed.");
        Attach(builder, scheduler, 985248);
        Check(trace.Count(s => s == "board A") == 1, "The board should stay open between loads.");
        builder.Dispose();
        int oldSize = trace.Count;
        Advance(scheduler, 40000);
        Check(trace.Count == oldSize && trace[^1] == "close", "A pacer outlived its session.");
    }

    private static void Timing()
    {
        var trace = new List<string>();
        var port = new Recorder(trace);
        using var builder = new UsbSidBuilder(port, "USBSID", port);
        var scheduler = new EventScheduler();
        var sid = Attach(builder, scheduler, 1_000_000);
        sid.Reset(); // Replaces the pending frame event.
        const long frame = 17_096_000;
        Advance(scheduler, 17096);
        Check(port.Nanoseconds == frame && trace.Count(s => s == "flush") == 1, "Wrong first frame.");
        port.Nanoseconds += frame + 1_000_000;
        Advance(scheduler, 3 * 17096 + 1);
        Check(port.Nanoseconds == 3 * frame, "Late frame shifted the pacing anchor.");
        port.Nanoseconds += 300_000_000;
        long before = port.Nanoseconds;
        Advance(scheduler, 5 * 17096 + 1);
        Check(port.Nanoseconds == before + frame, "Long pause failed to resynchronize.");

        port.BlockedUntil = long.MaxValue;
        int previous = trace.Count;
        before = port.Nanoseconds;
        sid.Write(90000, 0, 1);
        sid.Write(90001, 0, 2);
        Check(previous == trace.Count && port.Nanoseconds == before + 500_000_000, "Ring stall did not drop writes.");
        port.BlockedUntil = 0;
        sid.Write(90011, 0, 3);
        Check(trace[^1] == "write 0 0 3 9", "Incorrect delta after ring recovery.");
        port.BlockedUntil = port.Nanoseconds + 400_000;
        sid.Write(90012, 0, 4);
        Check(port.Nanoseconds == port.BlockedUntil && trace[^1] == "write 0 0 4 0", "Transient ring stall.");
    }

    private sealed class Recorder(List<string> trace) : IExSidTransport, IUsbSidTransport, IUsbSidTime
    {
        public long Nanoseconds { get; set; }
        public long BlockedUntil { get; set; }
        public void Wait(long nanoseconds) => Nanoseconds += nanoseconds;

        public bool FailMute { get; set; }
        public void Audio(ExSidAudio operation)
        {
            if (FailMute && operation == ExSidAudio.Mute) throw new IOException("Synthetic transport failure.");
            trace.Add($"audio {(int)operation}");
        }
        public void SelectClock(ExSidClock clock) => trace.Add($"clock {(int)clock}");
        public void SelectChip(ExSidChip chip) => trace.Add($"chip {(int)chip}");
        public void Delay(ushort cycles) => trace.Add($"delay {cycles}");
        public void Reset() => trace.Add("reset");
        public void Dispose() => Close();
        public void Write(ushort cycles, byte register, byte data) => trace.Add($"write {cycles} {register} {data}");
        public byte Read(ushort cycles, byte register)
        {
            trace.Add($"read {cycles} {register}");
            return (byte)(register + 0x40);
        }

        public IReadOnlyList<string> ListBoards() => ["A", "B"];
        public IReadOnlyList<UsbSidBoard> Open(IReadOnlyList<string> serials)
        {
            var boards = new List<UsbSidBoard>();
            foreach (string serial in serials)
            {
                if (serial == "absent") continue;
                trace.Add("board " + (serial.Length == 0 ? "first" : serial));
                boards.Add(serial == "B" ? new("B", [2, 0]) : new("A", [1]));
            }
            return boards;
        }

        public void ResetRingBuffers() => trace.Add("discard");
        public void ResetRegisters() => Reset();
        public void Start() => trace.Add("start");
        public void Unmute() => trace.Add("unmute");
        public void SetClockRate(int hertz, bool suspendSids) => trace.Add($"clock {hertz} {(suspendSids ? 1 : 0)}");
        public void Flush() => trace.Add("flush");
        public void Close() => trace.Add("close");
        public int RingFreeBytes(int logicalSid) => Nanoseconds < BlockedUntil ? 1023 : 1024;
        public void Write(int logicalSid, byte register, byte data, ushort cycles) =>
            trace.Add($"write {logicalSid} {register} {data} {cycles}");
    }

    private static string Native(string exe)
    {
        using var child = Process.Start(new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        }) ?? throw new InvalidOperationException("Failed to start hardware reference.");
        string result = child.StandardOutput.ReadToEnd();
        child.WaitForExit();
        Check(child.ExitCode == 0, $"Hardware reference exited with {child.ExitCode}.");
        return result.ReplaceLineEndings("\n");
    }
}
