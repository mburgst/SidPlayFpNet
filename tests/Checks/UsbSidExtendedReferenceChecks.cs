// SPDX-License-Identifier: GPL-3.0-or-later
// Compare synthetic uploads, player commands and stream IN completions with
// the USBSID-Pico C++ driver. Only the USB boundary is simulated.
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SidPlayFp;

namespace Checks;

internal static class UsbSidExtendedReferenceChecks
{
    private const string Baseline = "BDF1EFE18034672AC55A9FF1417F4BF078370D78B18EEB263E93A0287AA75C7D";
    private const uint TimeReply = 0xfe123456;
    private static bool NarrowLong => OperatingSystem.IsWindows() || !Environment.Is64BitProcess;

    internal static void Run() => Run(null);

    internal static void Run(string? native)
    {
        var bus = new Bus();
        using (var driver = new UsbSidTransport(bus))
        {
            driver.Open(["A", "B", "C"]);
            Player(driver, bus);
            Streams(driver, bus);
        }
        if (bus.OpenCount != 0) throw new InvalidOperationException("USBSID interface leaked.");
        string[] lines = bus.Trace.ToArray();
        if (native != null) Compare(native, lines);

        // Only the portable digest normalizes a verified 32-bit native long.
        // Compare() sees the unmodified trace, including the signed result.
        if (NarrowLong)
        {
            int index = Array.IndexOf(lines, $"time {unchecked((int)TimeReply)}");
            lines[index] = $"time {TimeReply}";
        }
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join('\n', lines))));
        Console.WriteLine($"USBSID stream and onboard player, {lines.Length} records, {digest}");
        if (digest != Baseline) throw new InvalidOperationException("USBSID extended trace changed.");
    }

    private static void Compare(string path, string[] actual)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath(path))
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        }) ?? throw new InvalidOperationException("Could not start USBSID reference.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000))
        {
            process.Kill();
            throw new TimeoutException("USBSID reference did not finish.");
        }
        // The injected command, transfer and disconnect errors go to stderr.
        if (process.ExitCode != 0) throw new InvalidOperationException(stderr.GetAwaiter().GetResult());
        string[] expected = stdout.GetAwaiter().GetResult().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        for (int i = 0; i < Math.Max(expected.Length, actual.Length); i++)
        {
            string left = expected.ElementAtOrDefault(i) ?? "<end>";
            string right = actual.ElementAtOrDefault(i) ?? "<end>";
            if (left != right)
                throw new InvalidOperationException($"USBSID record {i + 1} differs. Native '{left}', managed '{right}'.");
        }
    }

    private static int Bit(bool value) => value ? 1 : 0;
    private static string Hex(ReadOnlySpan<byte> bytes) => bytes.IsEmpty ? "-" : Convert.ToHexString(bytes);

    private static void Player(UsbSidTransport driver, Bus bus)
    {
        // Test the 62-byte payload boundary and the size field wrapping at 64 KiB.
        byte[] data = new byte[65537];
        for (int i = 0; i < data.Length; ++i) data[i] = (byte)(i * 73 + 19);
        foreach (int length in new[] { 0, 1, 61, 62, 63, 124, 125, 513, 65535, 65537 })
        {
            var type = (UsbSidFileType)(length % 3);
            int board = type == UsbSidFileType.Prg ? 1 : 0;
            int sent = driver.UploadTune(board, data.AsSpan(0, length), type);
            bus.Record($"upload {length} {(byte)type} {sent}");
        }
        for (int op = 0xd0; op <= 0xd3; ++op)
        {
            bus.FailedCommand = op;
            bus.Record($"abort {op} {driver.UploadTune(0, data.AsSpan(0, 91))}");
        }
        bus.FailedCommand = 0;
        foreach (uint ms in new[] { 0u, 1u, 0x89abcdefu, uint.MaxValue })
            bus.Record($"duration {driver.PlayerSetPlaytime(0, ms)}");
        foreach (byte song in new byte[] { 0, 255 }) bus.Record($"load {driver.PlayerLoad(1, song)}");
        for (int op = 0xe1; op <= 0xe6; ++op)
            bus.Record($"command {driver.PlayerCommand(0, (UsbSidPlayerCommand)op)}");
        bus.Record($"mute {driver.PlayerMute(0, 0, 0, true)}");
        bus.Record($"mute {driver.PlayerMute(0, 4, 3, false)}");
        bus.Record($"mute {driver.PlayerMute(1, 1, 0, true)}");
        for (int mode = 0; mode < 4; ++mode)
        {
            // Complete response, short read, read timeout and failed query write.
            bus.ShortRead = mode == 1;
            bus.FailedRead = mode == 2 ? 0xeb : 0;
            bus.FailedCommand = mode == 3 ? 0xeb : 0;
            long time = driver.PlayerTime(0);
            long expected = mode != 0 ? -1 : NarrowLong ? unchecked((int)TimeReply) : (long)TimeReply;
            if (time != expected) throw new InvalidOperationException($"PlayerTime returned {time}, expected {expected}.");
            bus.Record($"time {time}");
            bus.FailedRead = mode == 2 ? 0xea : 0;
            bus.FailedCommand = mode == 3 ? 0xea : 0;
            var state = new byte[5];
            bus.Record($"muted {Bit(driver.PlayerMuted(1, state))} {Hex(state)}");
        }
        bus.FailedCommand = 0;
    }

    private static byte[] Frame(int serial, int sid, byte session, int size = 63)
    {
        var frame = new byte[size];
        for (int i = 0; i < size; ++i) frame[i] = (byte)(serial * 11 + i * 7);
        frame[0] = 0x53;
        frame[1] = (byte)(0x14 | sid | ((serial & 7) << 5));
        frame[48] = session;
        return frame;
    }

    private static void Snapshot(UsbSidTransport driver, Bus bus, int board)
    {
        var memory = new byte[128];
        bus.Record($"memory {board} {driver.GetSidMemory(board, memory)} {Hex(memory)}");
        for (int sid = 0; sid < 4; ++sid)
        {
            bool ok = driver.GetStreamState(board, sid, out var s);
            bus.Record($"state {sid} {Bit(ok)} {s.Frames} {s.Tick} {s.Flags} {s.Cycles} {s.Processed}");
        }
        foreach (byte reg in new byte[] { 0, 0x1b, 0x38, 0x5c, 0x7f, 0xff })
            bus.Record($"cached {reg} {driver.ReadCached(board, reg)}");
        bus.Record($"running {Bit(driver.StreamRunning(board))} {driver.StreamErrors(board)}");
    }

    private static void Streams(UsbSidTransport driver, Bus bus)
    {
        for (int i = 0; i < 2; ++i) bus.Record($"features {driver.GetFeatures(0)}");
        foreach (int rate in new[] { -1, 65536 }) bus.Record($"rate {driver.StreamStart(0, rate)}");
        bus.Record($"unsupported {driver.StreamStart(1, 100, 1)}");
        bus.FailClaim = true;
        bus.Record($"busy {driver.StreamStart(0, 500, 2)}");
        bus.FailClaim = false;
        foreach (int size in new[] { -1, 10 })
        {
            bus.InfoLength = size;
            bus.Record($"rejected {driver.StreamStart(0, 500, 2)}");
        }
        bus.InfoLength = 16;
        bus.SubmitFailure = 3;
        bus.Record($"submit-failure {driver.StreamStart(0, 500, 2)}");
        bus.FailStart = true;
        bus.Record($"refused {driver.StreamStart(0, 65535, 0xff)}");
        bus.FailStart = false;
        driver.SetStreamCallback(0, frame => bus.Record($"callback {Hex(frame)}"));
        bus.InfoLength = 11;
        bus.Record($"start {driver.StreamStart(0, 0x1234, 0xfd)}");
        foreach (int size in new[] { 10, 11, 16 })
        {
            bus.InfoLength = size;
            var info = new byte[16];
            Array.Fill(info, (byte)0xff);
            bus.Record($"query {driver.StreamQuery(0, info)} {Hex(info)}");
        }
        Snapshot(driver, bus, 0);

        // The session increments from 255 to 0. A short packet, an oversized
        // packet, a different frame type and an old session all get discarded.
        bus.Complete(driver, 0, Frame(1, 0, 0, 62));
        bus.Complete(driver, 0, Frame(2, 0, 0, 64));
        var other = Frame(3, 0, 0);
        other[0] = 0x54;
        bus.Complete(driver, 0, other);
        bus.Complete(driver, 0, Frame(4, 0, 255));
        bus.Complete(driver, 0, [], 2);
        for (int i = 0; i < 5; ++i) bus.Complete(driver, 0, Frame(i + 5, i % 4, 0));
        Snapshot(driver, bus, 0);
        driver.SetStreamCallback(0, null);
        bus.SubmitFailure = 1;
        bus.Complete(driver, 0, Frame(10, 1, 0));
        bus.Complete(driver, 0, [], 1);
        Snapshot(driver, bus, 0);
        bus.Complete(driver, 0, [], 1);
        bus.Complete(driver, 0, [], 1);
        bus.Record($"drained {Bit(driver.StreamRunning(0))} {driver.StreamErrors(0)}");
        for (int i = 0; i < 2; ++i) bus.Record($"stop {driver.StreamStop(0)}");
        Snapshot(driver, bus, 0);

        bus.Record($"all {driver.StreamStartAll()}");
        bus.Complete(driver, 0, Frame(11, 0, 1));
        bus.Complete(driver, 2, Frame(12, 2, 0));
        Snapshot(driver, bus, 0);
        Snapshot(driver, bus, 2);
        bus.Record($"restart {driver.StreamStart(0, 65535, 0x20)}");
        bus.Complete(driver, 0, Frame(13, 1, 1));
        bus.Complete(driver, 0, Frame(14, 3, 2));
        Snapshot(driver, bus, 0);
        bus.Complete(driver, 2, [], 5);
        bus.Record($"unplug {Bit(driver.BoardLost(2))} {driver.StreamErrors(2)}");
        driver.StreamStopAll();
        bus.Record($"gone {driver.StreamStart(2, 100, 1)}");
    }

    private sealed record ReadSlot(Memory<byte> Buffer, TaskCompletionSource<int> Result);

    private sealed class Port(char serial)
    {
        internal readonly char Serial = serial;
        internal readonly ConcurrentQueue<ReadSlot> Pending = new();
        internal byte Session = 255;
    }

    private sealed class Bus : ISidUsbBus
    {
        private readonly Port[] ports = [new('A'), new('B'), new('C')];
        internal readonly ConcurrentQueue<string> Trace = new();
        internal int OpenCount, FailedCommand, FailedRead, SubmitFailure, InfoLength = 16;
        internal bool ShortRead, FailClaim, FailStart;

        internal void Record(string line) => Trace.Enqueue(line);

        public IReadOnlyList<SidUsbDevice> Enumerate(ushort vendorId, ushort productId) =>
            vendorId == 0xcafe && productId == 0x4011
                ? new[] { "C", "B", "A" }.Select(s => new SidUsbDevice(s, s, "Pico", vendorId, productId)).ToArray()
                : [];

        public ISidUsbConnection Open(SidUsbDevice device, params byte[] interfaces)
        {
            if (interfaces is not [0, 1]) throw new InvalidOperationException("Unexpected CDC interface.");
            ++OpenCount;
            return new Connection(this, ports[device.Serial[0] - 'A'], false);
        }

        // Complete precisely one transfer, then wait for the real receive loop
        // to replenish the queue or retire that slot. No wall-clock pacing.
        internal void Complete(UsbSidTransport driver, int board, byte[] bytes, int status = 0)
        {
            var port = ports[board];
            int count = port.Pending.Count;
            uint errors = driver.StreamErrors(board);
            if (!port.Pending.TryDequeue(out var slot)) throw new InvalidOperationException("Empty stream queue.");
            Record($"packet {port.Serial} {status} {Hex(bytes)}");
            if (status == 0)
            {
                bytes.CopyTo(slot.Buffer);
                slot.Result.SetResult(bytes.Length);
            }
            else
            {
                slot.Result.SetException(status switch
                {
                    2 => new TimeoutException(),
                    5 => new IOException("Unplugged", new Win32Exception(1167)),
                    _ => new IOException("Simulated transfer error")
                });
            }

            bool Completed() => port.Pending.Count == count ||
                (driver.StreamErrors(board) > errors && (count > 1 || !driver.StreamRunning(board)));
            if (!SpinWait.SpinUntil(Completed, TimeSpan.FromSeconds(5)))
                throw new TimeoutException("The USBSID receive loop did not finish a transfer.");
        }
    }

    private sealed class Connection(Bus bus, Port port, bool stream) : ISidUsbConnection
    {
        private byte lastCommand;
        public int MaxPacketSize(byte endpoint) => 64;
        public void ResetPipe(byte endpoint) => throw new InvalidOperationException("Unexpected pipe reset.");
        public void AbortPipe(byte endpoint) => throw new InvalidOperationException("Stream cancellation failed.");

        public void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs)
        {
            lastCommand = data[1];
            int n = data[0] == 0xd2 && lastCommand == bus.FailedCommand ? -1 : data.Length;
            bus.Record($"out {port.Serial} {endpoint} {timeoutMs} {Hex(data)} {n}");
            if (n < 0) throw new TimeoutException();
        }

        public int Read(byte endpoint, Span<byte> data, int timeoutMs)
        {
            if (timeoutMs == 15 || lastCommand == bus.FailedRead)
            {
                bus.Record($"in {port.Serial} {endpoint} {timeoutMs} {data.Length} timeout");
                throw new TimeoutException();
            }
            ReadOnlySpan<byte> reply = lastCommand switch
            {
                0x57 or 0x39 => [1],
                0x3a => [0],
                0x81 => [15],
                0x80 => [100],
                0x37 => [0x37,0x7f,0x10,0,0x30,0,0,0,0,0,0,0xff],
                0x82 => [(byte)(port.Serial == 'A' ? 0xc1 : port.Serial == 'B' ? 0x80 : 0x40)],
                0xeb => [0xfe,0x12,0x34,0x56],
                0xea => [0x0b,1,2,4,7],
                _ => throw new InvalidOperationException("Unknown USBSID query.")
            };
            int n = Math.Min(data.Length, reply.Length - Bit(bus.ShortRead));
            reply[..n].CopyTo(data);
            bus.Record($"in {port.Serial} {endpoint} {timeoutMs} {data.Length} {Hex(data[..n])}");
            return n;
        }

        public ISidUsbConnection OpenInterface(byte number)
        {
            bus.Record($"claim {port.Serial} {number} {Bit(!bus.FailClaim)}");
            if (bus.FailClaim) throw new IOException("Busy");
            ++bus.OpenCount;
            return new Connection(bus, port, true);
        }

        public void ControlOut(byte requestType, byte request, ushort value, ushort index, ReadOnlySpan<byte> data, int timeoutMs)
        {
            int n = request == 0x10 && bus.FailStart ? -1 : data.Length;
            bus.Record($"control {port.Serial} {requestType} {request} {value} {index} {timeoutMs} {Hex(data)} {n}");
            if (n < 0) throw new IOException("Unsupported rate");
            if (request == 0x10) port.Session++;
        }

        public int ControlIn(byte requestType, byte request, ushort value, ushort index, Span<byte> data, int timeoutMs)
        {
            ReadOnlySpan<byte> info = [1,63,0x34,0x12,4,0,0,0,0x0f,0,port.Session,0,1,2,3,4];
            int n = Math.Min(data.Length, bus.InfoLength);
            if (n > 0) info[..n].CopyTo(data);
            bus.Record($"info {port.Serial} {requestType} {request} {value} {index} {data.Length} {timeoutMs} {n} " +
                       Hex(data[..Math.Max(n, 0)]));
            if (n < 0) throw new TimeoutException();
            return n;
        }

        public ValueTask<int> ReadAsync(byte endpoint, Memory<byte> data, CancellationToken cancellationToken = default)
        {
            bool ok = bus.SubmitFailure == 0 || --bus.SubmitFailure != 0;
            bus.Record($"submit {port.Serial} {endpoint} {data.Length} 0 {Bit(ok)}");
            if (!ok) throw new IOException("Simulated submission failure.");
            var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => result.TrySetCanceled(cancellationToken));
            port.Pending.Enqueue(new(data, result));
            return new ValueTask<int>(result.Task);
        }

        public void Dispose()
        {
            --bus.OpenCount;
            if (!stream) return;
            int cancelled = 0;
            while (port.Pending.TryDequeue(out var read))
            {
                if (!read.Result.Task.IsCanceled)
                    throw new InvalidOperationException("Released USBSID interface with transfers outstanding.");
                ++cancelled;
            }
            bus.Record($"release {port.Serial} 7 {cancelled}");
        }
    }
}
