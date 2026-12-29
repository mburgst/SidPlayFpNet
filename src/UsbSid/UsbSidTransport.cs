// SPDX-License-Identifier: GPL-3.0-or-later
// C# port, 2026-12-29, of USBSID-Pico-driver in libsidplayfp 3.3.0.
// src/builders/usbsid-builder/driver/src/USBSID{,_Manager}.{h,cpp}
// Copyright (C) 2024-2026 LouD. Distributed without warranty.

using System.Diagnostics;

namespace SidPlayFp;

/// <summary>Board metadata cached during open. Invalid socket data is represented by an empty block.</summary>
public readonly record struct UsbSidBoardInfo(string Serial, int SidCount, int FmOplSid, int PcbVersion,
    int FirmwareVersion, ReadOnlyMemory<byte> SocketConfig);

/// <summary>Board number and firmware register block, both zero-based. SID type is the firmware nibble.</summary>
public readonly record struct UsbSidLogicalSlot(int Board, int LocalSlot, int SidType);

/// <summary>
/// USBSID-Pico board manager for the CDC interfaces. Each open board has one
/// writer thread. Call the public API from a single controlling thread, and
/// close or dispose the transport when finished. No board opens on construction.
/// </summary>
public sealed partial class UsbSidTransport : IUsbSidTransport, IDisposable
{
    private const ushort VendorId = 0xcafe;
    private const ushort ProductId = 0x4011;
    private readonly ISidUsbBus bus;
    private readonly int timeoutMs;
    private readonly List<UsbSidPort> ports = [];
    private bool disposed;

    public UsbSidTransport() : this(SidUsbBus.System) { }
    /// <summary>Set a finite transfer timeout in milliseconds. Zero uses CDC's default of no timeout.</summary>
    public UsbSidTransport(int timeoutMs) : this(SidUsbBus.System, timeoutMs) { }
    public UsbSidTransport(ISidUsbBus bus, int timeoutMs = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMs);
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.timeoutMs = timeoutMs;
    }

    public IReadOnlyList<UsbSidBoard> Boards { get; private set; } = [];
    public IReadOnlyList<UsbSidBoardInfo> BoardInfo { get; private set; } = [];
    public IReadOnlyList<UsbSidLogicalSlot> LogicalMap { get; private set; } = [];
    public int BoardCount => ports.Count;
    public int TotalSids => LogicalMap.Count;
    public bool AnyBoardLost => ports.Exists(static port => port.Lost);
    public bool BoardLost(int board) => Board(board)?.Lost == true;
    public int FirmwareVersion(int board) => Board(board)?.FirmwareVersion ?? -1;
    public int GetClockRate(int board) => Board(board)?.ClockRate ?? 0;
    public int GetFeatures(int board) => Board(board)?.Features ?? -1;

    public IReadOnlyList<string> ListBoards()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return bus.Enumerate(VendorId, ProductId).Select(static d => d.Serial).ToArray();
    }

    /// <summary>
    /// Open requested boards in serial order. An empty list selects all boards,
    /// one empty serial selects the first. Busy or absent boards are skipped.
    /// The builder checks for a partial result before assigning any SIDs.
    /// </summary>
    public IReadOnlyList<UsbSidBoard> Open(IReadOnlyList<string> serials)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(serials);
        Close();
        var available = bus.Enumerate(VendorId, ProductId);
        var boards = new List<UsbSidBoard>();
        var info = new List<UsbSidBoardInfo>();
        var slots = new List<UsbSidLogicalSlot>();
        var selected = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (SidUsbDevice device in Select(available, serials))
            {
                if (device.VendorId != VendorId || device.ProductId != ProductId) continue;
                if (!selected.Add(device.Path)) continue;
                UsbSidPort port;
                try
                {
                    port = UsbSidPort.Open(bus, device, timeoutMs);
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
                {
                    continue;
                }

                int index = ports.Count;
                ports.Add(port);
                info.Add(port.Info);
                int[] blocks = AddSlots(index, port.Info, slots);
                boards.Add(new UsbSidBoard(device.Serial, Array.AsReadOnly(blocks)));
            }
            Boards = boards.AsReadOnly();
            BoardInfo = info.AsReadOnly();
            LogicalMap = slots.AsReadOnly();
            return Boards;
        }
        catch
        {
            Close();
            throw;
        }
    }

    private static IEnumerable<SidUsbDevice> Select(IReadOnlyList<SidUsbDevice> devices, IReadOnlyList<string> serials)
    {
        if (serials.Count == 0) return devices;
        return serials.SelectMany(serial => devices.Where(d => serial.Length == 0 || d.Serial == serial).Take(1));
    }

    private static int[] AddSlots(int board, UsbSidBoardInfo info, List<UsbSidLogicalSlot> slots)
    {
        var config = info.SocketConfig.Span;
        var found = new List<UsbSidLogicalSlot>(4);
        if (config.IsEmpty)
        {
            for (int i = 0; i < info.SidCount; i++) found.Add(new(board, i, 0));
        }
        else
        {
            // The first and second slot IDs are the low and high nibbles.
            // Their SID types are in the opposite order, high then low.
            for (int socket = 0; socket < 2; socket++)
            {
                byte enabled = config[2 + 3 * socket];
                if ((enabled >> 4) != 1) continue;
                byte ids = config[8 + socket], types = config[4 + 3 * socket];
                found.Add(new(board, ids & 15, types >> 4));
                if ((enabled & 15) == 1) found.Add(new(board, ids >> 4, types & 15));
            }
            bool mirror = (config[10] & 1) != 0;
            bool invalid = found.Exists(static item => item.LocalSlot > 3) ||
                (!mirror && found.DistinctBy(static item => item.LocalSlot).Count() != found.Count);
            if (invalid)
            {
                // Older firmware did not fill in the IDs. Use socket order.
                for (int i = 0; i < found.Count; i++) found[i] = found[i] with { LocalSlot = i };
            }
            else
            {
                found = found.OrderBy(static item => item.LocalSlot)
                    .DistinctBy(static item => item.LocalSlot).ToList();
            }
        }
        slots.AddRange(found);
        return found.Select(static item => item.LocalSlot).ToArray();
    }

    private UsbSidPort? Board(int index) => (uint)index < ports.Count ? ports[index] : null;
    private UsbSidPort? Route(int sid) => (uint)sid < TotalSids ? ports[LogicalMap[sid].Board] : null;

    public void SetClockRate(int hertz, bool suspendSids) => SetClockRate(hertz, suspendSids, false);
    public void SetClockRate(int hertz, bool suspendSids, bool force)
    {
        foreach (var port in ports) port.SetClockRate(hertz, suspendSids, force);
    }

    public void Start() { foreach (var port in ports) port.Reset(); }
    public void ResetRegisters() => Broadcast(0xce, 1);
    public void Mute() => Broadcast(0xcc);
    public void Unmute() => Broadcast(0xcd);
    public void SetMuted(bool muted) => Broadcast(muted ? (byte)0xcc : (byte)0xcd, 1);
    public void Pause() => Broadcast(0xca);
    public void ClearBus() => Broadcast(0xd1);

    private void Broadcast(byte command, byte arg = 0)
    {
        foreach (var port in ports) port.Command(command, arg);
    }

    public void ResetRingBuffers() { foreach (var port in ports) port.ResetRing(); }
    public int RingFreeBytes(int logicalSid) => Route(logicalSid)?.FreeBytes ?? 0;

    /// <summary>Queue one timed write. The register is already board-local.</summary>
    public void Write(int logicalSid, byte register, byte data, ushort cycles) =>
        Route(logicalSid)?.Enqueue([register, data, (byte)(cycles >> 8), (byte)cycles]);

    /// <summary>Queue complete four-byte records, register, value, delay high, delay low.</summary>
    public void WriteBatch(int logicalSid, ReadOnlySpan<byte> items) => Route(logicalSid)?.Enqueue(items);

    /// <summary>Signal the board writers. This does not block the emulation thread.</summary>
    public void Flush() { foreach (var port in ports) port.Flush(); }
    public void FlushBoard(int logicalSid) => Route(logicalSid)?.Flush();

    /// <summary>Wait for previously flushed packets to complete, using one deadline for all boards.</summary>
    public bool WaitForIdle(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        long start = Stopwatch.GetTimestamp();
        foreach (var port in ports)
            if (!port.WaitForIdle(start, timeout)) return false;
        return true;
    }

    /// <summary>The native asynchronous read is disabled while the ring writer runs.</summary>
    public byte Read(int logicalSid, byte register) => Route(logicalSid) is null ? (byte)0 : (byte)0xff;

    /// <summary>Request a synchronous register read over the command channel.</summary>
    public byte SingleRead(int logicalSid, byte register) => Route(logicalSid)?.SingleRead(register) ?? 0;

    /// <summary>Read 1 to 63 registers. Returns the requested count or -1 on failure.</summary>
    public int ReadMulti(int logicalSid, ReadOnlySpan<byte> registers, Span<byte> values) =>
        Route(logicalSid)?.ReadMulti(registers, values) ?? -1;

    public void Close()
    {
        List<Exception>? failures = null;
        foreach (var port in ports)
        {
            try { port.Dispose(); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        ports.Clear();
        Boards = [];
        BoardInfo = [];
        LogicalMap = [];
        if (failures != null) throw new AggregateException("Unable to close all USBSID boards.", failures);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Close();
    }
}
