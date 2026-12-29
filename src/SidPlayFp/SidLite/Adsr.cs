// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2025-2026 Leandro Nini
// Based on cRSID lightweight RealSID by Hermit (Mihaly Horvath).
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/builders/sidlite-builder/sidlite/ADSR.h and ADSR.cpp.

namespace SidPlayFp.SidLite;

/// <summary>One SIDLite envelope, stepped in groups of up to seven CPU cycles.</summary>
internal struct Adsr
{
    private const byte Gate = 0x01;
    private const byte Attack = 0x80;
    private const byte DecaySustain = 0x40;
    private const byte CounterEnabled = 0x10;

    private int rateCounter;
    private byte state;
    private byte exponentCounter;
    internal byte Counter { get; private set; }

    internal void Clock(byte[] registers, int offset, int cycles)
    {
        int ad = registers[offset + 5];
        int sr = registers[offset + 6];
        int previousGate = state & Gate;
        if (previousGate != (registers[offset + 4] & Gate))
        {
            if (previousGate != 0)
                state &= CounterEnabled;
            else
                state = Gate | Attack | DecaySustain | CounterEnabled;
        }

        bool attack = (state & Attack) != 0;
        bool decay = (state & DecaySustain) != 0;
        int period = Tables.AdsrPrescale[attack ? ad >> 4 : decay ? ad & 15 : sr & 15];

        // Matching a period that has already passed requires a full 15-bit wrap.
        rateCounter = (rateCounter + cycles) & 0x7fff;
        if (rateCounter < period || rateCounter >= period + cycles)
            return;
        rateCounter -= period;
        if (!attack && ++exponentCounter != Tables.AdsrExponent[Counter])
            return;
        exponentCounter = 0;
        if ((state & CounterEnabled) == 0)
            return;

        if (attack)
        {
            if (++Counter == 0xff)
                state &= 0xff ^ Attack;
        }
        else if (!decay || Counter != (sr & 0xf0) + (sr >> 4))
        {
            if (--Counter == 0)
                state &= 0xff ^ CounterEnabled;
        }
    }
}
