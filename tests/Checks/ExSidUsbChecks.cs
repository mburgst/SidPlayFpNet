// SPDX-License-Identifier: GPL-2.0-only
// Synthetic FTDI device and byte-for-byte checks against libexsid 2.1.0.
// No hardware is opened. See tools/exsid-usb-reference.c for the C driver run.
using System.Diagnostics;
using System.Security.Cryptography;
using SidPlayFp;

namespace Checks;

internal static class ExSidUsbChecks
{
    private const string Baseline = "3B3D24E02D0B81AE088182C297E775511E9305285DC7F25FD269A70151AE0AF2";

    internal static void Run() => Run(null);

    internal static void Run(string? native)
    {
        using var wire = new MemoryStream();
        int blocks = 0;
        foreach (bool plus in new[] { false, true })
        foreach (bool threaded in new[] { false, true })
        {
            var usb = new Connection(wire);
            var bus = new Bus(usb, plus);
            using (var port = ExSidTransport.Open(bus, "target", threaded))
            {
                Check(port.Model == (plus ? ExSidModel.Plus : ExSidModel.Standard) &&
                      port.HardwareVersion == 0x4207 && port.Threaded == threaded, "identification");
                Exercise(port, plus, threaded);
            }
            Check(usb.Closed && usb.Received == (threaded ? 2 : 76), "read count and close");
            blocks += usb.Writes;
        }

        byte[] bytes = RecoverDriverBuffers(wire);
        if (native != null)
        {
            byte[] expected = Reference(native);
            if (!bytes.AsSpan().SequenceEqual(expected))
            {
                int first = bytes.AsSpan().CommonPrefixLength(expected);
                throw new InvalidDataException($"exSID USB differs at {first}, C# {bytes.Length}, C {expected.Length}.");
            }
        }
        Check(blocks == 306 && Convert.ToHexString(SHA256.HashData(bytes)) == Baseline, "native baseline");
        Boundaries();
        Console.WriteLine($"exSID USB: {blocks} bulk OUT requests, 205 driver buffers, {bytes.Length - 410} payload bytes, both models and output modes.");
    }

    // The native probe records calls to the FTDI wrapper. In this fixed
    // corpus every such call ends in a request shorter than 4096 bytes.
    private static byte[] RecoverDriverBuffers(MemoryStream wire)
    {
        wire.Position = 0;
        using var r = new BinaryReader(wire);
        using var frames = new MemoryStream();
        using var w = new BinaryWriter(frames);
        int buffers = 0;
        while (wire.Position < wire.Length)
        {
            int total = 0;
            long start = frames.Position;
            w.Write((ushort)0);
            int size;
            do
            {
                size = r.ReadUInt16();
                Check(size is > 0 and <= 4096, "bulk request length");
                w.Write(r.ReadBytes(size));
                total += size;
            } while (size == 4096);
            frames.Position = start;
            w.Write(checked((ushort)total));
            frames.Position = frames.Length;
            ++buffers;
        }
        Check(buffers == 205, "driver buffer count");
        return frames.ToArray();
    }

    private static void Exercise(ExSidTransport port, bool plus, bool threaded)
    {
        foreach (var operation in Enum.GetValues<ExSidAudio>()) port.Audio(operation);
        foreach (var clock in Enum.GetValues<ExSidClock>()) port.SelectClock(clock);
        foreach (var chip in Enum.GetValues<ExSidChip>()) port.SelectChip(chip);
        port.Reset();
        port.Write(0, 0x18, 15);
        port.Delay(0);
        port.Delay(11);
        byte value = 15;
        for (int i = 0; i < 512; i++)
        {
            if (i % 17 == 0) port.SelectChip((ExSidChip)(i & 1));
            if (i % 13 == 0) port.Delay((ushort)(i * 43 % 503));
            if (i % 7 == 0)
            {
                bool read = port.TryRead((ushort)(i * 31 % 41), (byte)(0x19 + i % 4), out value);
                Check(read != threaded, "read mode");
            }
            else value = (byte)(i * 59 + (i >> 2));
            port.Write((ushort)((i * 23 + 1) % 47), (byte)(i % 25), value);
        }
        for (int i = 0; i < 5; i++)
        {
            port.Delay(65535);
            port.Write((ushort)i, 0x18, (byte)i);
        }
        port.Reset();
        port.Delay(plus ? (ushort)47617 : (ushort)39685);
        port.Write(0, 0x15, 0x9d); // address fills one buffer, data starts the next
        port.Audio(ExSidAudio.Mute);
    }

    private static void Boundaries()
    {
        using (var stream = new MemoryStream())
        {
            var cable = new Connection(stream);
            using var builder = new ExSidBuilder(() => ExSidTransport.Open(new Bus(cable, true), "target"));
            using (var chip = builder.Lock(SidModel.Mos8580))
            {
                chip.Write(0x04, 0x41);
                chip.Advance(100);
                chip.Write(0x1f, 0x47); // updates the bus, not the physical SID
                Check(chip.Read(0x1b) == 2 && chip.Read(0x19) == 0x47, "threaded builder latch");
            }
            Check(cable.Closed && cable.Received == 2 && cable.Writes > 2, "threaded builder shutdown");
        }
        using var wire = new MemoryStream();
        var noMatch = new Connection(wire);
        Throws<IOException>(() => ExSidTransport.Open(new Bus(noMatch, true), "TARGET"));
        Check(noMatch.Controls == 0, "serial filtering");

        var multi = new Connection(wire) { Fault = "multi" };
        using (var port = ExSidTransport.Open(new Bus(multi, false), "target", threaded: false))
        {
            Check(port.HardwareVersion == 0x4207, "packed version");
            for (int i = 0; i < 62; i++)
                Check(port.Read(1, 0x19) == i, "status bytes between two FTDI packets");
        }

        foreach (string fault in new[] { "setup", "endpoint", "timeout", "short" })
        {
            var bad = new Connection(wire) { Fault = fault };
            if (fault == "timeout")
                Throws<TimeoutException>(() => ExSidTransport.Open(new Bus(bad, false), "target"));
            else
                Throws<IOException>(() => ExSidTransport.Open(new Bus(bad, false), "target"));
            Check(bad.Closed, "aborted handshake");
        }

        foreach (bool threaded in new[] { true, false })
        {
            var failing = new Connection(wire) { Fault = "write" };
            using (var port = ExSidTransport.Open(new Bus(failing, false), "target", threaded))
            {
                port.Write(0, 1, 0);
                Throws<IOException>(port.Flush);
            }
            Check(failing.Closed, "failed transfer cleanup");
        }

        var combined = new Connection(wire) { CombinedVersion = true };
        var direct = ExSidTransport.Open(new Bus(combined, false), "target", threaded: false);
        using (direct)
        {
            Check(direct.HardwareVersion == 0x4207, "two version bytes per packet");
            Throws<ArgumentOutOfRangeException>(() => direct.Write(0, 0xff, 0));
            Throws<ArgumentOutOfRangeException>(() => direct.Read(0, 0x18));
            Throws<ArgumentOutOfRangeException>(() => direct.SelectChip((ExSidChip)3));
            Throws<ArgumentOutOfRangeException>(() => direct.SelectClock((ExSidClock)3));
            Throws<ArgumentOutOfRangeException>(() => direct.Audio((ExSidAudio)6));
            direct.SelectChip(ExSidChip.Both);
            Throws<InvalidOperationException>(() => direct.Read(0, 0x1b));
            direct.SelectChip(ExSidChip.Mos6581);
            Check(direct.Read(100, 0x1c) == 0x85, "synchronous read");
        }
        direct.Dispose();
        Throws<ObjectDisposedException>(direct.Reset);

        var buffered = new Connection(wire);
        using var output = ExSidTransport.Open(new Bus(buffered, false), "target");
        output.Write(11, 0x03, 0x41);
        Check(output.Threaded && output.Read(3, 0x19) == 0x41 && buffered.Writes == 1, "suppressed read");
        output.Flush();
        output.Flush();
        Check(buffered.Writes == 2 && buffered.WorkerWrite, "explicit flush");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidDataException($"exSID USB: {label} failed.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"exSID USB expected {typeof(T).Name}.");
    }

    private sealed class Bus(Connection connection, bool plus) : ISidUsbBus
    {
        public IReadOnlyList<SidUsbDevice> Enumerate(ushort vendorId, ushort productId)
        {
            Check(vendorId == 0x403 && productId is 0x6001 or 0x6015, "VID/PID");
            string product = productId == 0x6001 ? "exSID USB" : "exSID+ USB";
            var device = new SidUsbDevice("match", "target", product, vendorId, productId);
            var candidates = new List<SidUsbDevice>
            {
                device with { Path = "serial converter", Product = product + " UART" },
                device with { Path = "other", Serial = "other" },
                device with { Path = "busy" }
            };
            if ((productId == 0x6015) == plus) candidates.Add(device);
            return candidates;
        }

        public ISidUsbConnection Open(SidUsbDevice device, params byte[] interfaces)
        {
            if (device.Path == "busy") throw new IOException("Synthetic busy board.");
            Check(device.Path == "match" && interfaces is [0], "device and interface");
            return connection;
        }
    }

    private sealed class Connection(Stream wire) : ISidUsbConnection
    {
        private readonly int caller = Environment.CurrentManagedThreadId;
        private bool statusOnly = true;
        internal int Controls, Writes, Received;
        internal bool Closed, WorkerWrite, CombinedVersion;
        internal string? Fault;

        public int MaxPacketSize(byte endpoint) => endpoint is 0x02 or 0x81 && Fault != "endpoint" ? 64 : 0;

        public void ControlOut(byte requestType, byte request, ushort value, ushort index,
            ReadOnlySpan<byte> data, int timeoutMs)
        {
            ReadOnlySpan<(int, int, int)> sequence = [(0, 0, 1), (3, 0x4138, 0), (3, 1, 0), (4, 8, 1), (2, 0, 1), (9, 1, 1)];
            Check(!Closed && requestType == 0x40 && data.IsEmpty && timeoutMs > 0 &&
                  sequence[Controls++] == (request, value, index), "FTDI control setup");
            if (Fault == "setup") throw new IOException("Synthetic control failure.");
        }

        public void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs)
        {
            Check(!Closed && Controls == 6 && endpoint == 2 && timeoutMs > 0 && !data.IsEmpty, "bulk OUT");
            if (Writes++ == 0) Check(data is [0xfe, 0xfd], "version request");
            else if (Fault == "write") throw new IOException("Synthetic transfer failure.");
            WorkerWrite |= Environment.CurrentManagedThreadId != caller;
            wire.WriteByte((byte)data.Length);
            wire.WriteByte((byte)(data.Length >> 8));
            wire.Write(data);
        }

        public int Read(byte endpoint, Span<byte> data, int timeoutMs)
        {
            Check(!Closed && Writes > 0 && endpoint == 0x81 && data.Length == 4096 && timeoutMs > 0, "bulk IN");
            if (Fault == "timeout") throw new TimeoutException();
            if (Fault == "short") return 1;
            data[0] = 0x01;
            data[1] = 0x60;
            if (statusOnly) { statusOnly = false; return 2; }
            if (Fault == "multi")
            {
                data[2] = 0x42;
                data[3] = 7;
                for (int x = 0; x < 60; ++x) data[4 + x] = (byte)x;
                data[64] = 1;
                data[65] = 0x60;
                data[66] = 60;
                data[67] = 61;
                return 68;
            }
            if (Received == 0 && CombinedVersion)
            {
                Received = 2;
                data[2] = 0x42;
                data[3] = 7;
                return 4;
            }
            int i = Received++;
            data[2] = i == 0 ? (byte)0x42 : i == 1 ? (byte)7 : (byte)(0x85 + 37 * (i - 2));
            return 3;
        }

        public void Dispose() { Check(!Closed, "duplicate close"); Closed = true; }
        public void ResetPipe(byte endpoint) => throw new InvalidOperationException();
        public void AbortPipe(byte endpoint) => throw new InvalidOperationException();
    }

    private static byte[] Reference(string path)
    {
        var start = new ProcessStartInfo(Path.GetFullPath(path))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        using var process = Process.Start(start) ?? throw new IOException("Cannot start exSID reference.");
        using var data = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(data);
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException($"exSID reference exited with {process.ExitCode}.");
        return data.ToArray();
    }
}
