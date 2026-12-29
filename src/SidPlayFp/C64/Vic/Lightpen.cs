// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2021 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2009-2014 VICE Project
// Copyright 2007-2010 Antti Lankila
// Copyright 2001 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/c64/VIC_II/lightpen.h.

namespace SidPlayFp.C64;

internal sealed class Lightpen
{
    private int lastLine, cyclesPerLine;
    private bool triggered;

    internal byte X { get; private set; }
    internal byte Y { get; private set; }

    internal void SetScreenSize(int height, int width)
    {
        lastLine = height - 1;
        cyclesPerLine = width;
    }

    internal void Reset()
    {
        X = Y = 0;
        triggered = false;
    }

    internal void Untrigger() => triggered = false;

    internal bool Retrigger()
    {
        if (triggered) return false;
        triggered = true;
        X = cyclesPerLine == 65 ? (byte)0xd5 : (byte)0xd1;
        Y = 0;
        return true;
    }

    internal bool Trigger(int lineCycle, int rasterY)
    {
        if (triggered) return false;
        triggered = true;
        if (rasterY == lastLine && lineCycle > 0) return false;

        // The X latch counts pairs of pixels from cycle 13. On 65-cycle
        // lines the horizontal counter stalls for a cycle after cycle 61.
        int x = (lineCycle < 13 ? lineCycle + cyclesPerLine : lineCycle) - 13;
        if (cyclesPerLine == 65 && x > 61 - 13)
            x--;
        X = (byte)((x << 2) + 2);
        Y = (byte)(rasterY & 0xff);
        return true;
    }
}
