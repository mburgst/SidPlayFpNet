// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2014 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2009-2014 VICE Project
// Copyright 2007-2010 Antti Lankila
// Copyright 2001 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/c64/VIC_II/sprites.h.

namespace SidPlayFp.C64;

/// <summary>Sprite DMA, expansion flip-flops and six-bit memory counters.</summary>
internal sealed class Sprites(byte[] registers)
{
    private readonly byte[] mc = new byte[8];
    private readonly byte[] mcBase = new byte[8];
    private int expansion, dma;

    internal void Reset()
    {
        expansion = 0xff;
        dma = 0;
        Array.Clear(mc);
        Array.Clear(mcBase);
    }

    internal bool IsDma(int mask) => (dma & mask) != 0;

    internal void UpdateMc()
    {
        for (int i = 0; i < 8; i++)
            if (IsDma(1 << i))
                mc[i] = (byte)((mc[i] + 3) & 0x3f);
    }

    internal void UpdateMcBase()
    {
        for (int i = 0; i < 8; i++)
        {
            int mask = 1 << i;
            if ((expansion & mask) == 0) continue;
            mcBase[i] = mc[i];
            if (mcBase[i] == 0x3f)
                dma &= ~mask;
        }
    }

    internal void CheckExp() => expansion ^= dma & registers[0x17];

    internal void CheckDisplay() => mcBase.CopyTo(mc, 0);

    internal void CheckDma(int rasterY)
    {
        int candidates = registers[0x15] & ~dma;
        if (candidates == 0) return;
        for (int i = 0; i < 8; i++)
        {
            int mask = 1 << i;
            if ((candidates & mask) == 0 || (rasterY & 0xff) != registers[2 * i + 1])
                continue;
            dma |= mask;
            mcBase[i] = 0;
            expansion |= mask;
        }
    }

    internal void LineCrunch(byte data, int lineCycle)
    {
        int released = ~(data | expansion) & 0xff;
        if (lineCycle == 14)
        {
            // Clearing expansion between the two counter updates interleaves
            // selected bits of the old and new addresses.
            for (int i = 0; i < 8; i++)
                if ((released & (1 << i)) != 0)
                    mc[i] = (byte)((0x2a & mcBase[i] & mc[i]) | (0x15 & (mcBase[i] | mc[i])));
        }
        expansion |= released;
    }
}
