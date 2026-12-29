// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 oplemu.h, c64opl.h and OplBank.h, 2026-12-29.
// Copyright 2011-2026 Leandro Nini, 2007-2010 Antti Lankila and 2000-2001 Simon White.
using SidPlayFp.Opl;

namespace SidPlayFp.C64;

/// <summary>Sound Expander at $DF00–$DFFF. Its sample clock is independent of the SID.</summary>
internal sealed class OplDevice
{
    private readonly OplChip chip;
    private readonly Action<long, byte, byte>? observe;
    private readonly float ratio;
    private short[] samples;
    private long accessTime;
    private float error;
    private byte address;
    private int count;

    internal OplDevice(PlaybackOptions options, double previousFrequency, long previousAccess)
    {
        chip = new OplChip(options.OplModel, options.SampleRate);
        observe = options.OplWrite;
        samples = new short[options.SampleRate / 40 + 16];
        // Player::config uses the old C64 speed before selecting the new model.
        ratio = options.SampleRate / (float)previousFrequency;
        accessTime = previousAccess;
    }

    internal long AccessTime => accessTime;
    internal Span<short> Buffer => samples.AsSpan(0, count);
    internal OplModel Model => chip.Model;
    internal void BeginBlock() => count = 0;

    internal void Flush(long time)
    {
        // Preserve the upstream sign and single-precision rounding. Even a zero-cycle
        // access can produce one sample if a positive fractional error remains.
        float exact = (time - accessTime) * ratio + error;
        float rounded = MathF.Ceiling(exact);
        error = rounded - exact;
        accessTime = time;
        // After a scheduler reset the native clock has a negative first delta.
        // Its render loop performs no iterations and warm-up discards the count.
        if (rounded <= 0) return;
        int n = (int)rounded;
        if (count + n > samples.Length) Array.Resize(ref samples, Math.Max(count + n, samples.Length * 2));
        chip.Render(samples.AsSpan(count, n));
        count += n;
    }

    // The native mixer reads exactly the SID frame count, regardless of how many
    // OPL samples were generated. Reuse the buffer across blocks, including its tail.
    internal ReadOnlySpan<short> ForMix(int frames)
    {
        if (frames > samples.Length) Array.Resize(ref samples, frames);
        return samples.AsSpan(0, frames);
    }

    internal byte Read(long time, ushort port)
    {
        Flush(time);
        return (port & 0x7f) == 0x60 ? chip.ReadIO() : (byte)0;
    }

    internal void Write(long time, ushort port, byte data)
    {
        Flush(time);
        switch (port & 0x7f)
        {
            case 0x40:
                address = data;
                chip.WriteIO(0, data);
                break;
            case 0x50:
                chip.WriteIO(1, data);
                observe?.Invoke(time, address, data);
                break;
        }
    }
}
