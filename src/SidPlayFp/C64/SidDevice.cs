// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 c64/c64sid.h and sidemu.{h,cpp}, 2026-12-29.
// Copyright 2011-2025 Leandro Nini, 2007-2010 Antti Lankila and 2000-2001 Simon White.

namespace SidPlayFp.C64;

/// <summary>One SID bank. Bus times are absolute Phi1 cycles since the last machine reset.</summary>
public abstract class SidDevice(int index, SidChip chip, SidModel model, PlaybackOptions options)
{
    private readonly Action<long, int, byte, byte>? observe = options.SidWrite;
    private int muted;
    private bool filterDisabled;
    private bool detached;
    internal bool IsDetached => detached;

    public ushort Address { get; } = chip.Address;
    public SidModel Model { get; } = model;
    internal byte[] Registers { get; } = new byte[32];
    internal virtual int? LiteLevel => null;

    // Hardware devices have no PCM output.
    protected short[] samples = [];
    public int Count { get; protected set; }
    internal ReadOnlySpan<short> Samples => samples.AsSpan(0, Count);
    internal Span<short> Buffer => samples.AsSpan(0, Count);

    internal void BeginBlock()
    {
        ObjectDisposedException.ThrowIf(detached, this);
        Count = 0;
    }

    internal void Reset()
    {
        BeginBlock();
        Array.Clear(Registers);
        // Power-on volume is written inside the chip. It is not a CPU write.
        // Voice masks and filter overrides belong to the device and survive reset.
        ResetCore(0x0f);
    }

    internal void Mute(int voice, bool enable)
    {
        if ((uint)voice < 4)
            muted = enable ? muted | (1 << voice) : muted & ~(1 << voice);
    }

    internal void Filter(bool enable) => filterDisabled = !enable;

    internal byte Read(long time, byte offset) => ReadCore(time, (byte)(offset & 31));

    internal void Write(long time, byte offset, byte value)
    {
        offset &= 31;
        // c64sid records the raw poke. Only the data reaching the SID is masked.
        Registers[offset] = value;
        byte data = value;
        switch (offset)
        {
            case 0x04 when (muted & 1) != 0:
            case 0x0b when (muted & 2) != 0:
            case 0x12 when (muted & 4) != 0:
                data &= 0x0e; // keep TEST, RING and SYNC
                break;
            case 0x17 when filterDisabled:
                data &= 0xf0;
                break;
            case 0x18 when (muted & 8) != 0:
                data |= 0x0f; // volume-based samples only
                break;
        }
        WriteCore(time, offset, data);
        observe?.Invoke(time, index, offset, value);
    }

    internal void Detach()
    {
        detached = true;
        Release();
    }

    /// <summary>Advance to an absolute Phi1 clock. Append PCM to samples and increase Count,
    /// or leave Count at zero for hardware. The player starts each block with Count zero.</summary>
    protected internal abstract void Flush(long time);
    protected virtual void Release() { }
    protected abstract void ResetCore(byte volume);
    protected abstract byte ReadCore(long time, byte offset);
    protected abstract void WriteCore(long time, byte offset, byte value);
}
