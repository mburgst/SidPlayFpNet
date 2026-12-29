// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 residfp-emu.cpp and sidlite-emu.cpp, 2026-12-29.
// Copyright 2011-2026 Leandro Nini, 2007-2010 Antti Lankila and 2001 Simon White.
using SidPlayFp.C64;

namespace SidPlayFp;

/// <summary>Shared clock, buffer and register synchronization for software SIDs.</summary>
internal abstract class SoftwareSidDevice : SidDevice
{
    private long accessTime;

    protected SoftwareSidDevice(int index, SidChip chip, SidModel model, PlaybackOptions options)
        : base(index, chip, model, options)
    {
        // Start with the native 20 ms buffer. A larger call can grow it safely.
        samples = new short[(int)MathF.Ceiling(options.SampleRate / 1000f * 20f)];
    }

    protected sealed override void ResetCore(byte volume)
    {
        accessTime = 0;
        ResetChip();
        WriteRegister(0x18, volume);
    }

    protected sealed override byte ReadCore(long time, byte offset)
    {
        Flush(time);
        return ReadRegister(offset);
    }

    protected sealed override void WriteCore(long time, byte offset, byte value)
    {
        Flush(time);
        WriteRegister(offset, value);
    }

    protected internal sealed override void Flush(long time)
    {
        int cycles = checked((int)(time - accessTime));
        if (cycles == 0) return;
        int required = checked(Count + GetOutputCount(cycles));
        if (required > samples.Length)
            Array.Resize(ref samples, Math.Max(required, samples.Length * 2));
        Count += Clock(cycles, samples.AsSpan(Count));
        accessTime = time;
    }

    protected abstract void ResetChip();
    protected abstract byte ReadRegister(byte offset);
    protected abstract void WriteRegister(byte offset, byte value);
    protected abstract int GetOutputCount(int cycles);
    protected abstract int Clock(int cycles, Span<short> output);
}
