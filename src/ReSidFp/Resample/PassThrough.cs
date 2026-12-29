// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2026 Leandro Nini <drfiemost@users.sourceforge.net>
// 2026-12-29: C# port of libresidfp 1.3.1, src/resample/PassThrough.h.

namespace ReSidFp;

internal sealed class PassThrough : Resampler
{
    private int outputValue;

    public override bool Input(int sample)
    {
        outputValue = sample;
        return true;
    }

    public override int Output() => outputValue;
    public override void Reset() => outputValue = 0;
    internal override Resampler Copy() => (PassThrough)MemberwiseClone();
    internal override void Transfer(NativeState state) => state.Field(584, ref outputValue);

    public override int GetOutputCount(int cycles)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cycles);
        return cycles;
    }
}
