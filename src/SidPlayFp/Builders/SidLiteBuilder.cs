// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 src/builders/sidlite-builder/sidlite.h,
// sidlite-builder.cpp and sidlite-emu.{h,cpp}, 2026-12-29.
// Copyright 2011-2026 Leandro Nini, 2007-2010 Antti Lankila and 2001 Simon White.
using SidPlayFp.C64;
using SidPlayFp.SidLite;

namespace SidPlayFp;

/// <summary>Lightweight SID emulation at 8,000 to 48,000 Hz with its own sample clock.</summary>
public sealed class SidLiteBuilder(string name = "SIDLite") : SidBuilder(name)
{
    public override SidEngine Engine => SidEngine.SidLite;
    public override string Credits =>
        "SIDLiteEmu V3.3.0 Engine:\n" +
        "\t(C) 2025-2026 Leandro Nini\n" +
        "MOS6581/CSG8580 (SID) Emulation:\n" +
        "\t(C) 2025-2026 Leandro Nini\n" +
        "\tBased on cRSID by Hermit (Mihaly Horvath)\n";

    protected override SidDevice Create(int index, SidChip chip, SidModel model,
        double cpuFrequency, PlaybackOptions options, EventScheduler scheduler)
    {
        var sid = new SidLiteChip { Model = model };
        // SIDLite takes the integer part of the builder's single-precision clock.
        if (!sid.SetSamplingParameters((int)(float)cpuFrequency, options.SampleRate))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid SIDLite clock or sample rate.");
        return new Device(index, chip, model, options, sid);
    }

    private sealed class Device(int index, SidChip chip, SidModel model, PlaybackOptions options, SidLiteChip sid)
        : SoftwareSidDevice(index, chip, model, options)
    {
        internal override int? LiteLevel => sid.Level;
        protected override void ResetChip() => sid.Reset();
        protected override byte ReadRegister(byte offset) => sid.Read(offset);
        protected override void WriteRegister(byte offset, byte value) => sid.Write(offset, value);
        protected override int GetOutputCount(int cycles) => sid.GetOutputCount(cycles);
        protected override int Clock(int cycles, Span<short> output) => sid.Clock(cycles, output);
    }
}
