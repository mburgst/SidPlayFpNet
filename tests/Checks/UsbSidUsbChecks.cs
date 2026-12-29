// SPDX-License-Identifier: GPL-3.0-or-later
// Offline USBSID-Pico transport tests. The operating system's USB bus is never opened.
using System.ComponentModel;
using SidPlayFp;

namespace Checks;

internal static class UsbSidUsbChecks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    internal static void Run()
    {
        DiscoveryAndMapping();
        CommandsAndReads();
        PacketsAndWraparound();
        ThroughBuilder();
        ErrorsAndShutdown();
    }

    private static void ThroughBuilder()
    {
        using var wire = new Port("Pico");
        using var usb = new UsbSidTransport(new Bus(wire));
        using (var builder = new UsbSidBuilder(usb))
        {
            builder.Boards("Pico");
            using var chip = builder.Lock(SidModel.Mos6581);
            chip.Advance(0x1235);
            chip.Write(0x04, 0x41);
            chip.Advance(17);
            chip.Write(0x18, 0x0f);
            builder.Flush();
            Check(usb.WaitForIdle(Limit) && wire.Packets.Count == 1, "builder flush");
            Check(Convert.ToHexString(wire.Packets[0].AsSpan(0, 9)) == "8804411234180F0010",
                "builder-to-CDC register values and cycle deltas");
        }
        Check(wire.Closed && usb.BoardCount == 0, "builder shutdown");
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("USBSID: " + reason);
    }

    private static void DiscoveryAndMapping()
    {
        using var a = new Port("A") { Config = [0x37, 0x7f, 0x11, 0, 0x23, 0x10, 0, 0x40, 0x02, 1, 0, 0xff] };
        using var b = new Port("B") { Config = [0x37, 0x7f, 0x10, 0, 0x30, 0x10, 0, 0x20, 2, 2, 1, 0xff] };
        using var c = new Port("C") { Config = [0x37, 0x7f, 0x11, 0, 0x23, 0, 0, 0, 0, 0, 0, 0xff] };
        using var d = new Port("D") { Config = [0x37, 0x7f], Count = 2 };
        using var busy = new Port("busy") { RejectControl = true };
        using var usb = new UsbSidTransport(new Bus(c, b, d, busy, a));
        Check(usb.ListBoards().SequenceEqual(["C", "B", "D", "busy", "A"]) && a.Commands.Count == 0,
            "enumeration touched the protocol or changed bus order");
        var boards = usb.Open(["A", "absent", "B", "busy", "C", "D"]);
        Check(boards.Count == 4 && busy.Closed, "failed to skip or clean up a busy connection");
        Check(boards.Select(board => board.Serial).SequenceEqual(["A", "B", "C", "D"]), "selection order");
        Check(usb.TotalSids == 8 && usb.LogicalMap.SequenceEqual(
            [new(0, 0, 3), new(0, 1, 4), new(0, 2, 2), new(1, 2, 3),
             new(2, 0, 2), new(2, 1, 3), new(3, 0, 0), new(3, 1, 0)]),
            "flipped, mirrored, duplicate or missing firmware IDs");
        Check(usb.BoardInfo[0].PcbVersion == 13 && usb.BoardInfo[0].FmOplSid == -1, "board metadata");
        usb.Write(3, 0x42, 0x88, 0x1234);
        usb.FlushBoard(3);
        Check(usb.WaitForIdle(Limit) && b.Packets.Count == 1 && a.Packets.Count == 0, "board routing");
        Check(Convert.ToHexString(b.Packets[0].AsSpan(0, 5)) == "8442881234", "cycled write byte order");
        usb.Close();
        Check(a.Closed && b.Closed && c.Closed && d.Closed && usb.BoardCount == 0, "close all boards");
    }

    private static void CommandsAndReads()
    {
        using var first = new Port("A") { StaleReplies = 2 };
        using var other = new Port("B");
        using var usb = new UsbSidTransport(new Bus(first, other), 250);
        Check(usb.Open([""]).Count == 1 && other.Commands.Count == 0, "first-board selection");
        Check(first.Drains == 3 && first.LastTimeout == 250 && first.Controls == 2, "CDC setup and drain");
        Check(first.Commands.SequenceEqual(["CC0000", "D10000", "CD0000", "D25700000000",
            "D23900000000", "D23A00000000", "D28101000000", "D28001000000", "D23700000000"]),
            "initial command order");
        usb.SetClockRate(985248, true);
        usb.SetClockRate(99, true);
        Check(first.Commands.Count == 9, "redundant clock change");
        usb.SetClockRate(985248, false, true);
        usb.SetClockRate(1023440, true);
        Check(first.Commands[^2] == "D25001000000" && first.Commands[^1] == "D25003010000", "clock encoding");
        Check(usb.GetFeatures(0) == 0x81 && usb.GetFeatures(0) == 0x81 && first.Commands.Count == 12, "feature cache");
        Check(usb.Read(0, 0x19) == 255 && usb.Read(4, 0x19) == 0 && first.Commands.Count == 12, "threaded read");

        Span<byte> values = stackalloc byte[64];
        byte[] regs = [0x19, 0x1a, 0x1b, 0x1c];
        first.ReplyLimit = 2;
        Check(usb.ReadMulti(0, regs, values) == 4 && values[..4].SequenceEqual(new byte[] { 0x4c, 0x4f, 0x4e, 0x49 }),
            "short batch read");
        Check(first.Commands[^3] == "44191A1B1C" && first.Commands[^1] == "401C00", "short read fallback");
        Check(usb.ReadMulti(0, [], values) == -1 && usb.ReadMulti(0, values, values) == -1 &&
              usb.ReadMulti(0, regs, values[..3]) == -1, "invalid batch sizes");
        first.FailInput = true;
        Check(usb.ReadMulti(0, regs, values) == -1 && first.PipeResets == 1, "input pipe recovery");

        using var old = new Port("old") { Version = [0x80, 8, .. "0.8.0-rc"u8] };
        using var legacy = new UsbSidTransport(new Bus(old));
        legacy.Open([]);
        Check(legacy.FirmwareVersion(0) == 80 && legacy.ReadMulti(0, regs, values) == 4 &&
              old.Commands.TakeLast(4).All(cmd => cmd.StartsWith("40", StringComparison.Ordinal)), "legacy reads");
    }

    private static void PacketsAndWraparound()
    {
        using var port = new Port("A");
        using var usb = new UsbSidTransport(new Bus(port));
        usb.Open([]);
        Check(usb.RingFreeBytes(0) == 8191 && usb.RingFreeBytes(-1) == 0, "ring capacity");
        usb.WriteBatch(0, new byte[64]);
        Check(!usb.WaitForIdle(TimeSpan.Zero) && usb.RingFreeBytes(0) == 8127, "64-byte reserve");
        usb.ResetRingBuffers();
        usb.Flush();
        Check(usb.WaitForIdle(Limit) && port.Packets.Count == 0, "stale writes survived reset");

        // Exactly 31 records make one complete packet plus the writer's reserve.
        usb.WriteBatch(0, new byte[124]);
        Check(port.Sent.Wait(Limit) && usb.RingFreeBytes(0) == 8127, "automatic transfer threshold");
        usb.ResetRingBuffers();
        Check(usb.WaitForIdle(Limit), "pending transfer");
        port.Packets.Clear();
        byte[] records = new byte[8188];
        for (int i = 0; i < records.Length; i++) records[i] = (byte)(i * 37 + (i >> 7));
        for (int pass = 0; pass < 3; pass++)
        {
            usb.WriteBatch(0, records);
            usb.Flush();
            Check(usb.WaitForIdle(Limit), "flush completion");
            int offset = 0;
            foreach (byte[] packet in port.Packets)
            {
                int n = Math.Min(60, records.Length - offset);
                Check(n > 0 && packet.Length == 64 && packet[0] == (0x80 | n) &&
                      packet.AsSpan(1, n).SequenceEqual(records.AsSpan(offset, n)) &&
                      !packet.AsSpan(1 + n).ContainsAnyExcept((byte)0), "packet payload, padding or ring wrap");
                offset += n;
            }
            Check(offset == records.Length && usb.RingFreeBytes(0) == 8191, "incomplete flush");
            port.Packets.Clear();
        }
    }

    private static void ErrorsAndShutdown()
    {
        using var a = new Port("A");
        using var b = new Port("B");
        using var usb = new UsbSidTransport(new Bus(a, b));
        usb.Open([]);
        void Transfer(bool fail)
        {
            a.FailWrite = fail;
            usb.Write(0, 1, 2, 3);
            usb.Flush();
            Check(usb.WaitForIdle(Limit), "failure trace timeout");
        }
        Transfer(true);
        Transfer(true);
        Transfer(false);
        Transfer(true);
        Transfer(true);
        Check(!usb.AnyBoardLost, "successful packet should reset the failure count");
        Transfer(true);
        Check(usb.BoardLost(0) && !usb.BoardLost(1), "three failed transfers");

        b.Disconnect = true;
        usb.Write(1, 0, 0, 0);
        usb.Flush();
        Check(usb.WaitForIdle(Limit) && usb.BoardLost(1), "immediate disconnect");
        usb.Close();

        using var blocked = new Port("blocked") { Block = true };
        using var active = new Port("active");
        using var pair = new UsbSidTransport(new Bus(blocked, active));
        pair.Open([]);
        pair.Write(0, 1, 1, 0);
        pair.Write(1, 2, 2, 0);
        pair.Flush();
        Check(blocked.Sent.Wait(Limit) && active.Sent.Wait(Limit) && !pair.WaitForIdle(TimeSpan.Zero),
            "one blocked writer stalled a second board");
        pair.Close();
        Check(blocked.Aborted && blocked.Closed && active.Closed, "abort before closing a blocked connection");
    }

    private sealed class Bus(params Port[] ports) : ISidUsbBus
    {
        public IReadOnlyList<SidUsbDevice> Enumerate(ushort vendorId, ushort productId)
        {
            Check(vendorId == 0xcafe && productId == 0x4011, "vendor/product");
            return ports.Select(p => new SidUsbDevice(p.Serial, p.Serial, "test", vendorId, productId)).ToArray();
        }

        public ISidUsbConnection Open(SidUsbDevice device, params byte[] interfaces)
        {
            Check(interfaces.SequenceEqual(new byte[] { 0, 1 }), "CDC interface numbers");
            return ports.Single(port => port.Serial == device.Serial);
        }
    }

    private sealed class Port(string serial) : ISidUsbConnection
    {
        public string Serial => serial;
        public byte[] Config = [0x37, 0x7f, 0x10, 0, 0x30, 0, 0, 0, 0, 0, 0, 0xff];
        public byte[] Version = [81];
        public byte Count = 1;
        public bool RejectControl, FailInput, FailWrite, Disconnect, Block, Closed, Aborted;
        public int Controls, Drains, PipeResets, LastTimeout, StaleReplies, ReplyLimit = 63;
        public readonly List<string> Commands = [];
        public readonly List<byte[]> Packets = [];
        public readonly ManualResetEventSlim Sent = new();
        private readonly ManualResetEventSlim release = new();
        private byte[] reply = [];

        public int MaxPacketSize(byte endpoint) => 64;

        public void ControlOut(byte requestType, byte request, ushort value, ushort index, ReadOnlySpan<byte> data, int timeoutMs)
        {
            if (RejectControl) throw new IOException("Synthetic open failure");
            Check(requestType == 0x21 && index == 0 && (Controls++ == 0
                ? request == 0x22 && value == 3 && data.IsEmpty
                : request == 0x20 && value == 0 && timeoutMs == 1000 && Convert.ToHexString(data) == "40548900000008"),
                "CDC control request");
        }

        public void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs)
        {
            Check(endpoint == 2, "OUT endpoint");
            if ((data[0] & 0xc0) == 0x80)
            {
                Sent.Set();
                if (Block && !release.Wait(Limit)) throw new TimeoutException();
                if (Disconnect) throw new IOException("Unplugged", new Win32Exception(1167));
                if (FailWrite) throw new TimeoutException();
                Packets.Add(data.ToArray());
                return;
            }
            Commands.Add(Convert.ToHexString(data));
            reply = data[0] switch
            {
                0xd2 => data[1] switch
                {
                    0x37 => Config, 0x39 => [Count], 0x3a => [0], 0x80 => Version,
                    0x81 => [13], 0x82 => [0x81], 0x57 => [1], _ => []
                },
                0x40 => [(byte)(data[1] ^ 0x55)],
                >= 0x41 and <= 0x7f => data[1..].ToArray().Take(ReplyLimit).Select(x => (byte)(x ^ 0x55)).ToArray(),
                _ => []
            };
        }

        public int Read(byte endpoint, Span<byte> data, int timeoutMs)
        {
            Check(endpoint == 0x82, "IN endpoint");
            if (data.Length == 128 && timeoutMs == 15)
            {
                if (++Drains <= StaleReplies) return 1;
                throw new TimeoutException();
            }
            if (FailInput) throw new IOException("Synthetic input halt");
            LastTimeout = timeoutMs;
            reply.CopyTo(data);
            return reply.Length;
        }

        public void ResetPipe(byte endpoint) { Check(endpoint == 0x82, "halted pipe"); PipeResets++; }
        public void AbortPipe(byte endpoint) { Check(endpoint == 2, "blocked pipe"); Aborted = true; release.Set(); }
        public void Dispose()
        {
            if (Closed) return;
            Closed = true;
            Sent.Dispose();
            release.Dispose();
        }
    }
}
