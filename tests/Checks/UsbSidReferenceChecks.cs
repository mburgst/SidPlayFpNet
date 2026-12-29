// SPDX-License-Identifier: GPL-3.0-or-later
// Compare synthetic CDC traffic with USBSID.cpp and USBSID_Manager.cpp.
// Neither side contacts hardware. The simulated device replies below are
// independent inputs to the two real packetizers and command implementations.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SidPlayFp;

namespace Checks;

internal static class UsbSidReferenceChecks
{
    private const string Baseline = "48847F23946D0C0FDC6CAB7AF27EE4C4301197CCEDFC08901A8A029058D5CC4C";

    internal static void Run() => Run(null);

    internal static void Run(string? native)
    {
        var bus = new Bus();
        using (var driver = new UsbSidTransport(bus))
            Exercise(driver, bus);
        string[] actual = bus.Trace.ToArray();
        if (native != null)
        {
            string[] reference = Query(native);
            for (int i = 0; i < Math.Max(reference.Length, actual.Length); i++)
            {
                string expected = reference.ElementAtOrDefault(i) ?? "<end>";
                string received = actual.ElementAtOrDefault(i) ?? "<end>";
                if (expected != received)
                    throw new InvalidOperationException($"USBSID transfer {i + 1} differs. Native '{expected}', managed '{received}'.");
            }
        }

        string digest = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join('\n', actual))));
        Console.WriteLine($"USBSID CDC, {actual.Length} trace records, {bus.Packets} timed packets, {bus.Writes} writes, {digest}");
        if (digest != Baseline || bus.OpenCount != 0)
            throw new InvalidOperationException("The USBSID trace changed or a simulated connection remained open.");
    }

    private static string[] Query(string native)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath(native))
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
        // The driver diagnoses the deliberately disabled threaded read and
        // injected board disconnect on stderr. Only stdout contains trace data.
        if (process.ExitCode != 0) throw new InvalidOperationException(stderr.GetAwaiter().GetResult());
        return stdout.GetAwaiter().GetResult().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    }

    private static void Exercise(UsbSidTransport driver, Bus bus)
    {
        void Record(string line) => bus.Trace.Enqueue(line);
        foreach (string board in driver.ListBoards()) Record($"found {board}");
        driver.Open(["A", "B", "C"]);
        Record($"opened {driver.BoardCount} {driver.TotalSids}");
        for (int i = 0; i < driver.BoardCount; i++)
        {
            var b = driver.BoardInfo[i];
            Record($"board {b.Serial} {b.SidCount} {b.FmOplSid} {b.PcbVersion} {driver.FirmwareVersion(i)}");
        }
        foreach (var slot in driver.LogicalMap)
            Record($"slot {slot.Board} {slot.LocalSlot} {slot.SidType}");

        driver.ResetRegisters();
        driver.Unmute();
        driver.Mute();
        driver.SetMuted(true);
        driver.SetMuted(false);
        foreach (int hz in new[] { 985248, 985248, 1022727, 1023440, 1022730, 1000000 })
            driver.SetClockRate(hz, true);
        driver.SetClockRate(1000000, false, true);

        Record($"threaded {driver.Read(3, 0x1b)}");
        Record($"single {driver.SingleRead(3, 0x3b)}");
        foreach (int sid in new[] { 0, 3, 5 })
        foreach (int count in new[] { 1, 7, 63 })
        {
            byte[] registers = new byte[count], values = new byte[count];
            for (int i = 0; i < count; i++) registers[i] = (byte)((i * 3 + 25) & 127);
            int read = driver.ReadMulti(sid, registers, values);
            Record($"read {sid} {read} {Convert.ToHexString(values)}");
        }

        driver.Write(0, 1, 2, 3);
        Record($"queued {driver.RingFreeBytes(0)}");
        driver.ResetRingBuffers();
        // Cover the packet boundary, reserve and wrap around the 8192-byte ring.
        foreach (int count in new[] { 1, 14, 15, 16, 31, 1500, 700 }) Burst(0, count, false);
        Burst(3, 41, true);
        Burst(5, 37, true);
        driver.Flush();
        driver.Start();
        Record($"lost {Convert.ToInt32(driver.AnyBoardLost)}");
        bus.FailWrites = true;
        for (int i = 0; i < 3; i++) Burst(3, 1, false);
        Record($"loss {Convert.ToInt32(driver.AnyBoardLost)} {Convert.ToInt32(driver.BoardLost(0))} " +
               $"{Convert.ToInt32(driver.BoardLost(1))} {Convert.ToInt32(driver.BoardLost(2))}");
        driver.Close();
        Record($"closed {driver.BoardCount} {driver.TotalSids}");

        void Burst(int sid, int count, bool batch)
        {
            ReadOnlySpan<ushort> delays = [0, 1, 255, 256, 0xdead, 65535];
            byte[] items = batch ? new byte[count * 4] : [];
            for (int i = 0; i < count; ++i)
            {
                byte reg = (byte)((13 * i + sid) & 127), data = (byte)(i * 83 + 17);
                ushort cycles = delays[i % delays.Length];
                if (!batch) driver.Write(sid, reg, data, cycles);
                else
                {
                    items[4 * i] = reg;
                    items[4 * i + 1] = data;
                    items[4 * i + 2] = (byte)(cycles >> 8);
                    items[4 * i + 3] = (byte)cycles;
                }
            }
            if (batch) driver.WriteBatch(sid, items);
            driver.FlushBoard(sid);
            if (!driver.WaitForIdle(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Timed USBSID packet did not finish.");
            Record($"free {sid} {driver.RingFreeBytes(sid)}");
        }
    }

    private sealed class Bus : ISidUsbBus
    {
        internal readonly ConcurrentQueue<string> Trace = new();
        internal int OpenCount, Packets, Writes;
        internal volatile bool FailWrites;

        public IReadOnlyList<SidUsbDevice> Enumerate(ushort vendorId, ushort productId)
        {
            if (vendorId != 0xcafe || productId != 0x4011) return [];
            // ISidUsbBus returns devices in physical bus / port order.
            return new[] { "C", "B", "A" }.Select(s => new SidUsbDevice(s, s, "Pico", vendorId, productId)).ToArray();
        }

        public ISidUsbConnection Open(SidUsbDevice device, params byte[] interfaces)
        {
            if (interfaces is not [0, 1]) throw new InvalidOperationException("Invalid USBSID CDC interfaces.");
            OpenCount++;
            return new Connection(this, device.Serial[0]);
        }
    }

    private sealed class Connection(Bus bus, char serial) : ISidUsbConnection
    {
        private byte[] last = [];
        public void Dispose() => bus.OpenCount--;
        public int MaxPacketSize(byte endpoint) => 64;
        public void ResetPipe(byte endpoint) => throw new InvalidOperationException("Unexpected CDC pipe reset.");
        public void AbortPipe(byte endpoint) => throw new InvalidOperationException("Unexpected CDC abort.");

        public void ControlOut(byte requestType, byte request, ushort value, ushort index, ReadOnlySpan<byte> data, int timeoutMs)
        {
            string hex = data.IsEmpty ? "-" : Convert.ToHexString(data);
            bus.Trace.Enqueue($"control {serial} {requestType} {request} {value} {index} {timeoutMs} {hex}");
        }

        public void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs)
        {
            if (timeoutMs != 0) throw new InvalidOperationException("Unexpected default CDC timeout.");
            last = data.ToArray();
            bus.Trace.Enqueue($"out {serial} {endpoint} {Convert.ToHexString(data)}");
            if ((data[0] & 0xc0) != 0x80) return;
            Interlocked.Increment(ref bus.Packets);
            Interlocked.Add(ref bus.Writes, (data[0] & 63) / 4);
            if (bus.FailWrites) throw new IOException("Synthetic transfer failure.");
        }

        public int Read(byte endpoint, Span<byte> data, int timeoutMs)
        {
            if (timeoutMs == 15)
            {
                bus.Trace.Enqueue($"drain {serial} {endpoint} {data.Length} {timeoutMs}");
                throw new TimeoutException("No stale bytes.");
            }
            if (timeoutMs != 0) throw new InvalidOperationException("Unexpected default CDC timeout.");
            byte[] response = Reply();
            int n = Math.Min(data.Length, response.Length);
            response.AsSpan(0, n).CopyTo(data);
            bus.Trace.Enqueue($"in {serial} {endpoint} {data.Length} {Convert.ToHexString(data[..n])}");
            return n;
        }

        private byte[] Reply()
        {
            if (last[0] == 0xd2)
                return last[1] switch
                {
                    0x57 => [(byte)(serial - 'A')],
                    0x39 => [(byte)(serial == 'A' ? 3 : 2)],
                    0x3a => [(byte)(serial == 'A' ? 3 : 0)],
                    0x81 => [15],
                    0x80 when serial == 'B' => [0x80, 9, .. "0.7.1-rc1"u8, .. new byte[53]],
                    0x80 => [(byte)(serial == 'A' ? 81 : 100)],
                    0x37 when serial == 'A' => [0x37,0x7f,0x11,1,0x23,0x10,0,0x40,2,3,4,0xff],
                    0x37 when serial == 'B' => [0x37,0x7f,0x10,0,0x30,0x10,1,0x20,0,0,0,0xff],
                    0x37 => [0x37,0x7f,0x10,0,0x20,0x10,0,0x30,1,1,1,0xff],
                    _ => throw new InvalidOperationException("Unexpected CDC configuration query.")
                };
            if ((last[0] & 0xc0) != 0x40) throw new InvalidOperationException("Unexpected CDC read.");
            int count = (last[0] & 63) switch { 0 => 1, 7 => 4, var n => n };
            var bytes = new byte[count];
            for (int i = 0; i < count; ++i) bytes[i] = (byte)(last[i + 1] ^ serial ^ 0xa5);
            return bytes;
        }
    }
}
