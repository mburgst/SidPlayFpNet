// SPDX-License-Identifier: GPL-2.0-or-later
// C# port and additional checks, 2026-12-29.
// Based on libresidfp v1.3.1 tests/TestEnvelopeGenerator.cpp.
// Copyright (C) 2014-2020 Leandro Nini
// Distributed without warranty. See the accompanying GNU General Public License.

using System;
using ReSidFp;

namespace Checks;

internal static class EnvelopeChecks
{
    internal static void Run()
    {
        ResetAndLatch();
        AttackRates();
        ReleaseDivider();
        SustainLevels();
        AdsrDelayBug();
        FlipFFto00();
        Flip00toFF();
    }

    private static void ResetAndLatch()
    {
        var env = new EnvelopeGenerator();
        Equal(0xaa, env.Output(), "power-on level");
        Equal(0, env.ReadEnv(), "power-on ENV3");
        env.Reset();
        env.Clock();
        env.Reset(); // A pending exponential step survives reset.
        Clock(env, 2);
        Equal(0xa9, env.Output(), "release after a second reset");
        Equal(0xaa, env.ReadEnv(), "ENV3 sampled before the decrement");
        env.Reset();
        Equal(0xa9, env.Output(), "reset preserves the counter");
        Equal(0xaa, env.ReadEnv(), "reset preserves ENV3");
        env.Clock();
        Equal(0xa9, env.ReadEnv(), "ENV3 catches up");
    }

    private static void AttackRates()
    {
        ReadOnlySpan<int> periods =
        [
            9, 32, 63, 95, 149, 220, 267, 313,
            392, 977, 1954, 3126, 3907, 11720, 19532, 31251
        ];
        for (int attack = 0; attack < periods.Length; ++attack)
        {
            var env = new EnvelopeGenerator();
            env.Reset();
            env.WriteAttackDecay((byte)(attack << 4));
            env.WriteControlReg(1);
            Clock(env, 2);
            Equal(0xab, env.Output(), $"attack {attack} begins");
            env.WriteControlReg(0xff); // Gate remains high.
            Clock(env, periods[attack]);
            Equal(0xab, env.Output(), $"attack {attack} before the step");
            env.Clock();
            Equal(0xac, env.Output(), $"attack {attack} step");
            Equal(0xab, env.ReadEnv(), $"attack {attack} ENV3");
        }
    }

    private static void ReleaseDivider()
    {
        var env = new EnvelopeGenerator();
        env.Reset();
        // Release rate zero ticks every nine cycles. The divider takes an
        // extra pipeline cycle when switching from one tick per step to two.
        ReadOnlySpan<(int Cycle, int Level)> thresholds =
        [
            (3, 0xa9), (687, 0x5d), (1390, 0x36), (2398, 0x1a),
            (3262, 0x0e), (4414, 0x06), (6034, 0x00)
        ];
        int elapsed = 0;
        foreach (var (cycle, level) in thresholds)
        {
            Clock(env, cycle - elapsed);
            Equal(level + 1, env.ReadEnv(), $"release before cycle {cycle}");
            Equal(level, env.Output(), $"release at cycle {cycle}");
            elapsed = cycle;
        }
        Clock(env, 40_000);
        Equal(0, env.Output(), "release holds zero");
    }

    private static void SustainLevels()
    {
        for (int sustain = 0; sustain < 16; ++sustain)
        {
            var env = new EnvelopeGenerator();
            env.Reset();
            env.WriteSustainRelease((byte)(sustain << 4));
            env.WriteControlReg(1);
            Clock(env, 10_000);
            Equal(sustain * 0x11, env.Output(), $"sustain {sustain}");
            env.WriteControlReg(0);
            Clock(env, 10_000);
            Equal(0, env.Output(), $"release from sustain {sustain}");
        }
    }

    private static void AdsrDelayBug()
    {
        var env = Released();
        env.Reset();
        env.WriteAttackDecay(0x70);
        env.WriteControlReg(1);
        Clock(env, 200);
        Equal(1, env.ReadEnv(), "before lowering the attack period");
        env.WriteAttackDecay(0x20);
        Clock(env, 200);
        Equal(1, env.ReadEnv(), "missed the shorter attack period");
        Clock(env, 32_767 + 63 + 3 - 400);
        Equal(1, env.ReadEnv(), "last delayed ENV3 sample");
        Equal(2, env.Output(), "attack resumes after LFSR wrap");
    }

    private static void FlipFFto00()
    {
        var env = Released();
        env.Reset();
        env.WriteAttackDecay(0x77);
        env.WriteSustainRelease(0x77);
        env.WriteControlReg(1);
        for (int i = 0; i < 80_000 && env.ReadEnv() != 0xff; ++i)
            env.Clock();
        Equal(0xff, env.ReadEnv(), "attack reaches full scale");
        env.WriteControlReg(0);
        Clock(env, 3);
        env.WriteControlReg(1);
        Clock(env, 315);
        Equal(0, env.ReadEnv(), "attack wraps from FF to 00");
    }

    private static void Flip00toFF()
    {
        var env = Released();
        env.WriteAttackDecay(0x77);
        env.WriteSustainRelease(0x77);
        env.WriteControlReg(1);
        Clock(env, 3);
        env.WriteControlReg(0);
        Clock(env, 315);
        Equal(0xff, env.ReadEnv(), "release wraps from 00 to FF");
        Clock(env, 313);
        Equal(0xfe, env.ReadEnv(), "release continues after wrapping");
    }

    private static EnvelopeGenerator Released()
    {
        // Reach the upstream fixture's zero level through register behaviour
        // alone. End one cycle into a nine-cycle period with the counter held.
        var env = new EnvelopeGenerator();
        env.Reset();
        Clock(env, 9 * 1000 + 1);
        Equal(0, env.ReadEnv(), "released fixture");
        return env;
    }

    private static void Clock(EnvelopeGenerator env, int cycles)
    {
        for (int i = 0; i < cycles; ++i)
            env.Clock();
    }

    private static void Equal(int expected, int actual, string context)
    {
        if (expected != actual)
            throw new InvalidOperationException($"Envelope {context}: expected {expected:X2}, got {actual:X2}.");
    }
}
