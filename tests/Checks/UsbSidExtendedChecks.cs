// SPDX-License-Identifier: GPL-3.0-or-later
// Stream, player and upload tests. All USB interfaces and payloads are synthetic.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using SidPlayFp;

namespace Checks;

internal static class UsbSidExtendedChecks
{
    internal static void Run()
    {
        Player();
        Stream();
        StreamFailures();
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("USBSID: " + reason);
    }

    private static void Until(Func<bool> ready, string reason) =>
        Check(SpinWait.SpinUntil(ready, TimeSpan.FromSeconds(5)), reason);

    private static void Player()
    {
        var board = new Board("one");
        using var usb = new UsbSidTransport(new Bus(board));
        usb.Open([]);
        Check(usb.SupportsFeature(0, UsbSidFeatures.Emulator | UsbSidFeatures.SidStream), "features");
        Check(!usb.SupportsFeature(1, UsbSidFeatures.Emulator), "missing board");
        foreach (var type in Enum.GetValues<UsbSidFileType>())
        foreach (int length in new[] { 0, 1, 62, 63, 124, 257, 65537 })
        {
            byte[] data = new byte[length];
            for (int i = 0; i < length; i++) data[i] = (byte)(i * 13 + 19);
            board.Writes.Clear();
            Check(usb.UploadTune(0, data, type) == length, "upload length");
            Check(board.Writes.Count == 3 + (length + 61) / 62, "upload packet count");
            Check(board.Writes[0][1] == 0xd0 && board.Writes[0][2] == (byte)type, "file type");
            Check(board.Writes.All(p => p.Length == 64 && p[0] == 0xd2), "upload packet envelope");
            for (int i = 0; i < length; i += 62)
            {
                var packet = board.Writes[1 + i / 62];
                int n = Math.Min(62, length - i);
                Check(packet[1] == 0xd1 && packet.AsSpan(2, n).SequenceEqual(data.AsSpan(i, n)) &&
                      !packet.AsSpan(2 + n).ContainsAnyExcept((byte)0), "data or padding");
            }
            Check(board.Writes[^2][1] == 0xd2 && board.Writes[^1][1] == 0xd3 &&
                  BinaryPrimitives.ReadUInt16BigEndian(board.Writes[^1].AsSpan(2)) == (ushort)length, "final size");
        }
        board.Writes.Clear();
        board.FailAt = 2;
        Check(usb.UploadTune(0, new byte[100]) == -1 && board.Writes.Count == 1, "failed upload continued");
        board.FailAt = -1;
        Check(usb.PlayerSetPlaytime(0, 0x12345678) == 6 && usb.PlayerLoad(0, 7) == 6 &&
              usb.PlayerCommand(0, UsbSidPlayerCommand.Previous) == 6 && usb.PlayerMute(0, 2, 1, true) == 6,
              "player writes");
        Check(board.Writes.Skip(1).Select(p => Convert.ToHexString(p)).SequenceEqual(
            ["D2D412345678", "D2E000070000", "D2E500000000", "D2E902010100"]), "player wire order");
        Span<byte> muted = stackalloc byte[5];
        long expectedTime = OperatingSystem.IsWindows() || !Environment.Is64BitProcess ? -2147483647L : 2147483649L;
        Check(usb.PlayerTime(0) == expectedTime && usb.TryGetPlayerTime(0, out uint rawTime) &&
              rawTime == 0x80000001U && usb.PlayerMuted(0, muted) &&
              Convert.ToHexString(muted) == "0102030405", "player status");
        board.Short = true;
        Check(usb.PlayerTime(0) == -1 && !usb.TryGetPlayerTime(0, out _) &&
              !usb.PlayerMuted(0, muted), "short status reply");
        int writes = board.Writes.Count;
        Check(!usb.RequestBootloader(0, false) && board.Writes.Count == writes, "unconfirmed bootloader request");
        Check(usb.RequestBootloader(0, true) && Convert.ToHexString(board.Writes[^1]) == "D40000",
            "explicit bootloader command on fake board");
    }

    private static void Stream()
    {
        var a = new Board("A") { Session = 255 };
        var b = new Board("B") { Features = 0x80 };
        using var usb = new UsbSidTransport(new Bus(a, b));
        usb.Open([]);
        Span<byte> info = stackalloc byte[16];
        info.Fill(255);
        a.InfoLength = 11;
        Check(usb.StreamQuery(0, info) == 0 && info[10] == 255 && info[11] == 0 && a.Stream!.Closed,
            "temporary interface query or zero fill");
        a.InfoLength = 16;
        int callbacks = 0;
        usb.SetStreamCallback(0, frame =>
        {
            if (usb.ReadCached(0, 0x43) == frame[15]) Interlocked.Increment(ref callbacks);
        });
        Check(usb.StreamStartAll(500) == 1 && usb.StreamRunning(0) && !usb.StreamRunning(1) &&
              b.Stream is null, "feature-gated stream start");
        var stream = a.Stream!;
        Check(stream.Start == "F4010000", "rate encoding");
        var frame = new byte[63];
        frame[0] = 0x53;
        frame[1] = 0xfe; // SID 2, high three flags
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), 0x1234);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), 0x89abcdef);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8), 0x76543210);
        frame[15] = 0xab;
        frame[48] = 255;
        stream.Deliver(frame); // stale session
        frame[48] = 0;
        stream.Deliver(frame[..62]);
        stream.Deliver(new byte[63]);
        stream.Deliver(frame);
        Until(() => Volatile.Read(ref callbacks) == 1, "stream callback or session wrap");
        Check(usb.GetStreamState(0, 2, out var state) &&
              state == new UsbSidStreamState(1, 0x1234, 0xe0, 0x89abcdef, 0x76543210), "frame metadata");
        Span<byte> memory = stackalloc byte[128];
        Check(usb.GetSidMemory(0, memory) == 4 && memory[0x43] == 0xab &&
              usb.ReadCached(0, 0xc3) == 0xab && usb.ReadCached(1, 0x43) == -1, "cache and routing");
        Check(usb.StreamStart(0, -1) == -1 && usb.StreamRunning(0), "invalid rate disrupted capture");
        Check(usb.StreamStart(0, 1000, 0xf2) == 0 && stream.Closed && stream.Stops == 1 &&
              a.Stream!.Start == "E8030200" && usb.GetSidMemory(0, memory) == 0 && memory[0x43] == 0,
              "restart, mask and cache clear");
        usb.StreamStopAll();
        Check(!usb.StreamRunning(0) && a.Stream!.Closed && usb.StreamStop(0) == 0, "stream stop");
    }

    private static void StreamFailures()
    {
        var board = new Board("A") { InfoLength = 10 };
        using var usb = new UsbSidTransport(new Bus(board));
        usb.Open([]);
        Check(usb.StreamStart(0) == -1 && board.Stream is { Closed: true, Stops: 0 }, "short info reply");
        board.InfoLength = 16;
        board.FailSubmit = 3;
        Check(usb.StreamStart(0) == -1 && board.Stream is { Closed: true, Stops: 1 }, "partial submission");
        board.FailSubmit = -1;
        Check(usb.StreamStart(0) == 0, "recovery after failed stream start");
        var stream = board.Stream!;
        stream.Deliver([], new TimeoutException());
        Until(() => stream.Requests.Count == 4, "timeout resubmission");
        Check(usb.StreamErrors(0) == 0, "timeout counted as a permanent error");
        for (int i = 0; i < 4; i++) stream.Deliver([], new IOException("Synthetic read failure"));
        Until(() => !usb.StreamRunning(0), "all four failed reads should stop the stream");
        Check(usb.StreamErrors(0) == 4 && usb.StreamStart(0) == 0 && usb.StreamErrors(0) == 0,
            "transfer error count or restart");
        board.Stream!.Deliver([], new IOException("Disconnected", new Win32Exception(1167)));
        Until(() => usb.BoardLost(0), "disconnect during capture");
        usb.Close();
        Check(board.Stream is { Closed: true, Stops: 0 }, "disconnect cleanup");
    }

    private sealed class Bus(params Board[] boards) : ISidUsbBus
    {
        public IReadOnlyList<SidUsbDevice> Enumerate(ushort vendorId, ushort productId) =>
            boards.Select(b => new SidUsbDevice(b.Serial, b.Serial, "test", vendorId, productId)).ToArray();
        public ISidUsbConnection Open(SidUsbDevice device, params byte[] interfaces) =>
            boards.Single(b => b.Serial == device.Serial);
    }

    private abstract class Connection : ISidUsbConnection
    {
        public bool Closed;
        public int MaxPacketSize(byte endpoint) => 64;
        public virtual void ControlOut(byte requestType, byte request, ushort value, ushort index,
            ReadOnlySpan<byte> data, int timeoutMs) { }
        public virtual void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs) => throw new NotSupportedException();
        public virtual int Read(byte endpoint, Span<byte> data, int timeoutMs) => throw new NotSupportedException();
        public void ResetPipe(byte endpoint) { }
        public void AbortPipe(byte endpoint) { }
        public void Dispose() => Closed = true;
    }

    private sealed class Board(string serial) : Connection, ISidUsbConnection
    {
        public string Serial => serial;
        public readonly List<byte[]> Writes = [];
        public int FailAt = -1, FailSubmit = -1, InfoLength = 16;
        public bool Short;
        public byte Features = 0xc0, Session;
        public Capture? Stream;

        public ISidUsbConnection OpenInterface(byte number)
        {
            Check(number == 7, "unexpected stream interface");
            return Stream = new Capture(this);
        }

        public override void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs)
        {
            if (Writes.Count + 1 == FailAt) throw new TimeoutException();
            Writes.Add(data.ToArray());
        }

        public override int Read(byte endpoint, Span<byte> data, int timeoutMs)
        {
            if (timeoutMs == 15) throw new TimeoutException();
            byte[] reply = Writes[^1][1] switch
            {
                0x57 or 0x39 => [1], 0x80 => [100], 0x82 => [Features],
                0xeb => [0x80, 0, 0, 1], 0xea => [1, 2, 3, 4, 5], _ => [0]
            };
            reply.CopyTo(data);
            return reply.Length - (Short ? 1 : 0);
        }
    }

    private sealed class Capture(Board board) : Connection, ISidUsbConnection
    {
        public readonly ConcurrentQueue<(Memory<byte> Buffer, TaskCompletionSource<int> Source)> Requests = new();
        public int Stops;
        public string? Start;
        private int submits;

        public int ControlIn(byte requestType, byte request, ushort value, ushort index, Span<byte> data, int timeoutMs)
        {
            Check(requestType == 0xc1 && request == 0x12 && index == 7 && data.Length == 16 &&
                  timeoutMs == 1000, "stream info request");
            data[10] = board.Session;
            return board.InfoLength;
        }

        public override void ControlOut(byte requestType, byte request, ushort value, ushort index,
            ReadOnlySpan<byte> data, int timeoutMs)
        {
            Check(requestType == 0x41 && index == 7 && timeoutMs == 1000, "stream control");
            if (request == 0x11) { Stops++; return; }
            Check(request == 0x10 && Requests.Count == 4 && data.Length == 4, "start before all reads submitted");
            Start = Convert.ToHexString(data);
            board.Session++;
        }

        public ValueTask<int> ReadAsync(byte endpoint, Memory<byte> data, CancellationToken cancellationToken)
        {
            Check(endpoint == 0x87 && data.Length == 64, "stream read");
            if (++submits == board.FailSubmit) throw new IOException("Synthetic submit failure");
            var source = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => source.TrySetCanceled());
            Requests.Enqueue((data, source));
            return new(source.Task);
        }

        public void Deliver(byte[] data, Exception? error = null)
        {
            if (!Requests.TryDequeue(out var read)) throw new InvalidOperationException("No pending stream read.");
            data.CopyTo(read.Buffer.Span);
            if (error is not null) read.Source.SetException(error);
            else read.Source.SetResult(data.Length);
        }
    }
}
