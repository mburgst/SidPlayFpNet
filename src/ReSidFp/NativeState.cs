// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2026 Leandro Nini <drfiemost@users.sourceforge.net>
// C# port of libresidfp 1.3.1 src/State.h and State.cpp.

using System.Runtime.InteropServices;

namespace ReSidFp;

// Offsets follow the little-endian x64 State.h layout (4-byte enums, byte bools,
// 8-byte doubles). Arrays store a field for each voice or filter in sequence.
// Share the mapping between the reader and writer, without pinning a CLR object.
internal readonly ref struct NativeState(ReadOnlySpan<byte> input, Span<byte> output)
{
    private readonly ReadOnlySpan<byte> source = input;
    private readonly Span<byte> destination = output;
    internal const int HeaderSize = 616;
    internal const int RingBytes = 2 * 2048 * sizeof(int);
    internal bool Reading => !source.IsEmpty;

    internal void Field<T>(int offset, ref T value) where T : unmanaged
    {
        if (Reading) value = MemoryMarshal.Read<T>(source[offset..]);
        else MemoryMarshal.Write(destination[offset..], in value);
    }

    internal void Flag(int offset, ref bool value)
    {
        if (Reading)
        {
            Require(source[offset] <= 1);
            value = source[offset] != 0;
        }
        else destination[offset] = value ? (byte)1 : (byte)0;
    }

    internal void History(int stage, int[] samples)
    {
        int offset = HeaderSize + stage * RingBytes;
        var ring = MemoryMarshal.AsBytes(samples.AsSpan());
        if (Reading)
        {
            source.Slice(offset, RingBytes).CopyTo(ring);
            Require(ring[..(RingBytes / 2)].SequenceEqual(ring[(RingBytes / 2)..]));
        }
        else ring.CopyTo(destination[offset..]);
    }

    internal static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Invalid libresidfp 1.3.1 state.");
    }
}

public sealed partial class Sid
{
    /// <summary>Size in bytes of the configured chip's libresidfp 1.3.1 x64 save state.</summary>
    public int StateSize
    {
        get
        {
            if (resampler is null) throw new InvalidOperationException("Set sampling parameters before saving.");
            return NativeState.HeaderSize + (method == SamplingMethod.Resample ? 2 * NativeState.RingBytes : 0);
        }
    }

    /// <summary>
    /// Save a little-endian libresidfp 1.3.1 x64 state. Returns zero if space is insufficient.
    /// The native format omits the output noise generator and narrows cutoff to eight bits.
    /// Use the parameterless SaveState for lossless managed snapshots.
    /// </summary>
    public int SaveState(Span<byte> destination)
    {
        int size = StateSize;
        if (destination.Length < size) return 0;
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
        destination = destination[..size];
        // C++ leaves padding and inactive resampler fields unspecified.
        destination.Clear();
        Transfer(new NativeState(default, destination));
        return size;
    }

    /// <summary>
    /// Import a trusted little-endian libresidfp 1.3.1 x64 state. The receiving chip
    /// keeps its current background noise level and generator phase, as in C++.
    /// Returns false for a short buffer. Invalid parameters throw InvalidDataException.
    /// </summary>
    public bool RestoreState(ReadOnlySpan<byte> source)
    {
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
        if (source.Length < NativeState.HeaderSize) return false;
        if (MemoryMarshal.Read<SamplingMethod>(source[568..]) == SamplingMethod.Resample &&
            source.Length < NativeState.HeaderSize + 2 * NativeState.RingBytes) return false;

        // Validate on an independent chip. A damaged history or invalid register
        // must never leave the active chip partially restored.
        var restored = new Sid();
        restored.Transfer(new NativeState(source, default));
        restored.output = output;
        restored.tuning.Noise = tuning.Noise;
        CopyFrom(restored);
        return true;
    }

    private void Transfer(NativeState state)
    {
        int offset = 0x380 + (int)((1.0 - Offset6581) * 0x200);
        ChipModel model = Model;
        CombinedWaveforms strength = WaveformStrength;
        double resistance = 1e3 + (1.0 - DcBlockerResistance) * 9e3;
        state.Field(8, ref offset);
        state.Field(12, ref model);
        state.Field(16, ref strength);
        state.Field(24, ref tuning.Leakage);
        state.Field(456, ref tuning.Curve6581);
        state.Field(464, ref tuning.Range6581);
        state.Field(472, ref tuning.Curve8580);
        state.Field(480, ref tuning.Caps);
        state.Field(544, ref resistance);
        state.Field(552, ref frequency);
        state.Field(560, ref samplingFrequency);
        state.Field(568, ref method);
        if (state.Reading)
        {
            NativeState.Require(offset is >= 0x380 and <= 0x580 &&
                tuning.Leakage is >= 0 and <= 1 && tuning.Curve6581 is >= 0 and <= 1 &&
                tuning.Range6581 is >= 0 and <= 1 && tuning.Curve8580 is >= 0 and <= 1 &&
                resistance is >= 1000 and <= 10000 && Enum.IsDefined(tuning.Caps));
            tuning.Offset = 1 - (offset - 0x380) / 512.0;
            tuning.Resistance = (10000 - resistance) / 9000;
            NativeState.Require(TrySetChipModel(model) && TrySetCombinedWaveforms(strength) &&
                TrySetSamplingParameters(frequency, method, samplingFrequency));
            FilterCurve6581 = tuning.Curve6581;
            FilterRange6581 = tuning.Range6581;
            FilterCurve8580 = tuning.Curve8580;
            Capacitors6581 = tuning.Caps;
        }

        digital.Transfer(state);
        filter6581.Transfer(state, 0, ref tuning.Enabled);
        filter8580.Transfer(state, 1, ref tuning.Enabled);
        external.Transfer(state);
        resampler!.Transfer(state);
    }
}
