// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libresidfp v1.3.1 src/EnvelopeGenerator.h and .cpp.
// Copyright 2011-2022 Leandro Nini <drfiemost@users.sourceforge.net> (header)
// Copyright 2011-2020 Leandro Nini <drfiemost@users.sourceforge.net> (implementation)
// Copyright 2018 VICE Project
// Copyright 2007-2010 Antti Lankila
// Copyright 2004,2010 Dag Lem <resid@nimrod.no>
// Distributed without warranty. See the accompanying GNU General Public License.

using System;

namespace ReSidFp;

/// <summary>One SID voice's attack, decay, sustain and release circuit.</summary>
internal sealed class EnvelopeGenerator
{
    private enum State { Attack, DecaySustain, Release }

    // Comparison values in the 15-bit shift register, in register nibble order.
    private static ReadOnlySpan<ushort> AdsrTable =>
    [
        0x007f, 0x3000, 0x1e00, 0x0660, 0x0182, 0x5573, 0x000e, 0x3805,
        0x2424, 0x2220, 0x090c, 0x0ecd, 0x010e, 0x23f7, 0x5237, 0x64a8
    ];

    private ushort lfsr = 0x7fff;
    private ushort rate;
    private uint exponentialCounter;
    private uint exponentialCounterPeriod = 1;
    private uint newExponentialCounterPeriod;
    private uint statePipeline;
    private uint envelopePipeline;
    private uint exponentialPipeline;
    private State state = State.Release;
    private State nextState = State.Release;
    private bool counterEnabled = true;
    private bool gate;
    private bool resetLfsr;
    private byte envelopeCounter = 0xaa;
    private byte attack;
    private byte decay;
    private byte sustain;
    private byte release;
    private byte env3;

    internal byte Output() => envelopeCounter;
    internal byte ReadEnv() => env3;
    internal EnvelopeGenerator Copy() => (EnvelopeGenerator)MemberwiseClone();

    internal void Transfer(NativeState buffer, int i)
    {
        buffer.Field(262 + 2 * i, ref lfsr);
        buffer.Field(268 + 2 * i, ref rate);
        int j = i * 4;
        buffer.Field(276 + j, ref exponentialCounter);
        buffer.Field(288 + j, ref exponentialCounterPeriod);
        buffer.Field(300 + j, ref newExponentialCounterPeriod);
        buffer.Field(312 + j, ref statePipeline);
        buffer.Field(324 + j, ref envelopePipeline);
        buffer.Field(336 + j, ref exponentialPipeline);
        buffer.Field(348 + j, ref state);
        buffer.Field(360 + j, ref nextState);
        buffer.Flag(372 + i, ref counterEnabled);
        buffer.Flag(375 + i, ref gate);
        buffer.Flag(378 + i, ref resetLfsr);
        buffer.Field(381 + i, ref envelopeCounter);
        buffer.Field(384 + i, ref attack);
        buffer.Field(387 + i, ref decay);
        buffer.Field(390 + i, ref sustain);
        buffer.Field(393 + i, ref release);
        buffer.Field(396 + i, ref env3);
        if (buffer.Reading)
            NativeState.Require(Enum.IsDefined(state) && Enum.IsDefined(nextState) &&
                attack < 16 && decay < 16 && release < 16 && lfsr < 0x8000);
    }

    internal void Reset()
    {
        // The level, ENV3 latch and pending exponential pipeline survive reset.
        envelopePipeline = 0;
        statePipeline = 0;
        attack = decay = sustain = release = 0;
        gate = false;
        resetLfsr = true;
        exponentialCounter = 0;
        exponentialCounterPeriod = 1;
        newExponentialCounterPeriod = 0;
        state = State.Release;
        counterEnabled = true;
        rate = AdsrTable[release];
    }

    internal void WriteControlReg(byte control)
    {
        bool nextGate = (control & 1) != 0;
        if (nextGate == gate)
            return;

        // A gate edge changes direction without restarting the rate counter.
        gate = nextGate;
        if (gate)
        {
            nextState = State.Attack;
            statePipeline = 2;
            if (resetLfsr || exponentialPipeline == 2)
                envelopePipeline = exponentialCounterPeriod == 1 || exponentialPipeline == 2 ? 2u : 4u;
            else if (exponentialPipeline == 1)
                statePipeline = 3;
        }
        else
        {
            nextState = State.Release;
            statePipeline = envelopePipeline > 0 ? 3u : 2u;
        }
    }

    internal void WriteAttackDecay(byte value)
    {
        attack = (byte)(value >> 4);
        decay = (byte)(value & 0x0f);
        if (state == State.Attack)
            rate = AdsrTable[attack];
        else if (state == State.DecaySustain)
            rate = AdsrTable[decay];
    }

    internal void WriteSustainRelease(byte value)
    {
        // Both nibbles of the counter must match the sustain nibble.
        sustain = (byte)((value & 0xf0) | (value >> 4));
        release = (byte)(value & 0x0f);
        if (state == State.Release)
            rate = AdsrTable[release];
    }

    internal void Clock()
    {
        // ENV3 samples the level at the beginning of the cycle.
        env3 = envelopeCounter;
        if (newExponentialCounterPeriod > 0)
        {
            exponentialCounterPeriod = newExponentialCounterPeriod;
            newExponentialCounterPeriod = 0;
        }

        if (statePipeline != 0)
            StateChange();

        // A stage completing this cycle takes priority over subsequent stages.
        if (envelopePipeline != 0 && --envelopePipeline == 0)
        {
            if (counterEnabled)
            {
                // Rapid gate changes can wrap the 8-bit counter in either direction.
                if (state == State.Attack)
                {
                    if (unchecked(++envelopeCounter) == 0xff)
                    {
                        nextState = State.DecaySustain;
                        statePipeline = 3;
                    }
                }
                else if (unchecked(--envelopeCounter) == 0)
                {
                    counterEnabled = false;
                }
                SetExponentialCounter();
            }
        }
        else if (exponentialPipeline != 0 && --exponentialPipeline == 0)
        {
            exponentialCounter = 0;
            if ((state == State.DecaySustain && envelopeCounter != sustain) || state == State.Release)
                envelopePipeline = 1;
        }
        else if (resetLfsr)
        {
            lfsr = 0x7fff;
            resetLfsr = false;
            if (state == State.Attack)
            {
                exponentialCounter = 0;
                envelopePipeline = 2;
            }
            else if (counterEnabled && unchecked(++exponentialCounter) == exponentialCounterPeriod)
            {
                exponentialPipeline = exponentialCounterPeriod != 1 ? 2u : 1u;
            }
        }

        // The ADSR delay bug follows from testing equality. A newly selected
        // rate already passed by the LFSR has to wait for the full wrap.
        if (lfsr != rate)
        {
            int feedback = ((lfsr << 14) ^ (lfsr << 13)) & 0x4000;
            lfsr = (ushort)((lfsr >> 1) | feedback);
        }
        else
        {
            resetLfsr = true;
        }
    }

    private void StateChange()
    {
        --statePipeline;
        switch (nextState)
        {
            case State.Attack:
                // The chip briefly selects the decay rate on the way to attack.
                if (statePipeline == 1)
                    rate = AdsrTable[decay];
                else if (statePipeline == 0)
                {
                    state = State.Attack;
                    rate = AdsrTable[attack];
                    counterEnabled = true;
                }
                break;
            case State.DecaySustain:
                if (statePipeline == 0)
                {
                    state = State.DecaySustain;
                    rate = AdsrTable[decay];
                }
                break;
            case State.Release:
                if ((state == State.Attack && statePipeline == 0) ||
                    (state == State.DecaySustain && statePipeline == 1))
                {
                    state = State.Release;
                    rate = AdsrTable[release];
                }
                break;
        }
    }

    private void SetExponentialCounter()
    {
        // These threshold crossings update the decay divider on the next clock.
        newExponentialCounterPeriod = envelopeCounter switch
        {
            0xff or 0x00 => 1,
            0x5d => 2,
            0x36 => 4,
            0x1a => 8,
            0x0e => 16,
            0x06 => 30,
            _ => 0
        };
    }
}
