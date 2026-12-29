// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libsidplayfp 3.3.0 src/builders/usbsid-builder/
// usbsid.h, usbsid-builder.cpp and usbsid-emu.{h,cpp}.
// Copyright 2024-2026 LouD.

using SidPlayFp.C64;

namespace SidPlayFp;

/// <summary>
/// A board and its firmware's ordered zero-based register blocks (0 to 3).
/// One board always exposes all four blocks, irrespective of configuration.
/// </summary>
public readonly record struct UsbSidBoard(string Serial, IReadOnlyList<int> Slots);

/// <summary>
/// The board manager supplied by the host. Open returns available boards
/// in requested order, skipping missing ones. A single empty serial selects
/// the first board in bus/port order. Configure the transport for queued,
/// cycle-timed writes. Close releases all opened boards.
/// </summary>
public interface IUsbSidTransport
{
    IReadOnlyList<string> ListBoards();
    IReadOnlyList<UsbSidBoard> Open(IReadOnlyList<string> serials);
    void Close();
    void ResetRingBuffers();
    void ResetRegisters();
    void Start();
    void Unmute();
    void SetClockRate(int hertz, bool suspendSids);
    void Flush();
    int RingFreeBytes(int logicalSid);

    /// <summary>
    /// The logical SID selects the board. The register includes the local
    /// block offset. A single board always receives logical SID zero.
    /// </summary>
    void Write(int logicalSid, byte register, byte data, ushort cycles);
}

/// <summary>
/// USBSID-Pico session shared by the SIDs of one player. Boards open on first
/// use and remain open until disposal, including between player loads.
/// The board supplies audio. No PCM samples are returned to the host.
/// </summary>
public sealed partial class UsbSidBuilder : SidBuilder
{
    public const int MaxSidsPerBoard = 4;
    private readonly IUsbSidTransport transport;
    private readonly IUsbSidTime time;
    private string[] serials = [];
    private Route[] routes = [];
    private Device?[] slots = [];
    private Device? pacer;
    private bool opened;

    private readonly record struct Route(int Board, int Logical, byte RegisterBase);

    /// <summary>Use the system USB backend. No board is opened until first use.</summary>
    public UsbSidBuilder() : this(new UsbSidTransport()) { }

    public UsbSidBuilder(IUsbSidTransport transport, string name = "USBSID")
        : this(transport, name, new UsbSidWallClock()) { }

    internal UsbSidBuilder(IUsbSidTransport transport, string name, IUsbSidTime time) : base(name)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.time = time;
    }

    public override SidEngine Engine => SidEngine.UsbSid;
    public override string Credits => "USBSID V3.3.0 Engine:\n\t(C) 2024-2026 LouD\n";

    /// <summary>List serials in USB bus/port order without opening a board.</summary>
    public IReadOnlyList<string> ListBoards()
    {
        ThrowIfDisposed();
        return transport.ListBoards().ToArray();
    }

    /// <summary>Select board serials before first use. Empty selects the first board.</summary>
    public void Boards(params string[] serials)
    {
        ThrowIfDisposed();
        if (!opened) this.serials = [.. serials];
    }

    public void Filter(bool enable)
    {
        ThrowIfDisposed();
        foreach (var device in Devices) device.Filter(enable);
    }

    public void Flush()
    {
        ThrowIfDisposed();
        if (opened) transport.Flush();
    }

    private void Open()
    {
        if (opened) return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string serial in serials)
        {
            if (string.IsNullOrEmpty(serial)) throw ErrorFor("empty board serial");
            if (!seen.Add(serial)) throw ErrorFor($"board {serial} listed twice");
        }

        var boards = transport.Open(serials.Length == 0 ? [""] : serials);
        if (boards.Count == 0)
            throw ErrorFor(serials.Length == 0
                ? "no USBSID-Pico board found"
                : "none of the requested boards could be opened");
        try
        {
            // A partial open would silently shift the remaining SID addresses.
            for (int i = 0; i < serials.Length; i++)
                if (i >= boards.Count || boards[i].Serial != serials[i])
                    throw ErrorFor($"board {serials[i]} not found or busy");

            var mapping = new List<Route>();
            if (boards.Count == 1)
            {
                for (int i = 0; i < MaxSidsPerBoard; i++)
                    mapping.Add(new Route(0, 0, (byte)(0x20 * i)));
            }
            else
            {
                for (int board = 0; board < boards.Count; board++)
                    foreach (int block in boards[board].Slots)
                    {
                        if ((uint)block >= MaxSidsPerBoard) throw ErrorFor("invalid register block");
                        mapping.Add(new Route(board, mapping.Count, (byte)(0x20 * block)));
                    }
            }

            routes = mapping.ToArray();
            slots = new Device?[routes.Length];
            lastWrite = new long[boards.Count];
            transport.ResetRegisters();
            transport.Start();
            opened = true;
        }
        catch
        {
            transport.Close();
            throw;
        }
    }

    private static InvalidOperationException ErrorFor(string text) => new("USBSID ERROR: " + text);

    protected override void DisposeCore()
    {
        if (!opened) return;
        opened = false;
        try
        {
            transport.Flush();
            // Do not race the final queued packet with reset or block behind a
            // stalled OUT. Close can abort a pending transfer on the worker.
            if (transport is UsbSidTransport usb && !usb.WaitForIdle(TimeSpan.FromMilliseconds(500))) return;
            transport.ResetRegisters();
            transport.Start();
        }
        finally
        {
            transport.Close();
        }
    }

    protected override SidDevice Create(int index, SidChip chip, SidModel model, double cpuFrequency,
                                        PlaybackOptions options, EventScheduler scheduler)
    {
        Open();
        int slot = Array.IndexOf(slots, null);
        if (slot < 0) throw ErrorFor($"all {slots.Length} SIDs in use");
        var device = new Device(index, chip, model, options, scheduler, this, slot);
        slots[slot] = device;
        if (pacer is null)
        {
            pacer = device;
            try { SetClockRate((float)cpuFrequency); }
            catch
            {
                device.Detach();
                throw;
            }
        }
        return device;
    }

    private sealed class Device : SidDevice
    {
        private readonly UsbSidBuilder owner;
        private readonly EventScheduler scheduler;
        private readonly int slot;
        private readonly ScheduledEvent frame;
        private byte bus;

        internal Device(int index, SidChip chip, SidModel model, PlaybackOptions options,
                        EventScheduler scheduler, UsbSidBuilder owner, int slot) : base(index, chip, model, options)
        {
            this.owner = owner;
            this.scheduler = scheduler;
            this.slot = slot;
            frame = new ScheduledEvent(Advance);
        }

        protected override void ResetCore(byte volume)
        {
            if (owner.pacer == this) owner.ResetBoards();
            scheduler.Cancel(frame);
            scheduler.Schedule(frame, owner.frameCycles, Phase.Phi1);
        }

        private void Advance()
        {
            // All slots keep a scheduled event so the pacer can be released.
            if (owner.pacer == this) owner.Pace(scheduler.GetTime(Phase.Phi1));
            scheduler.Schedule(frame, owner.frameCycles, Phase.Phi1);
        }

        protected override byte ReadCore(long time, byte offset) => bus;

        protected override void WriteCore(long time, byte offset, byte value)
        {
            bus = value;
            if (offset <= 0x18) owner.Write(owner.routes[slot], offset, value, time);
        }

        protected internal override void Flush(long time) { }

        protected override void Release()
        {
            scheduler.Cancel(frame);
            if (owner.slots[slot] != this) return;
            owner.slots[slot] = null;
            if (owner.pacer == this) owner.pacer = owner.slots.FirstOrDefault(device => device != null);
        }
    }
}
