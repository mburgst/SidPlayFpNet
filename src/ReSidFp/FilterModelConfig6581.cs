// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libresidfp v1.3.1 src/FilterModelConfig6581.h and .cpp.
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004,2010 Dag Lem
// Distributed without warranty. See the accompanying GNU General Public License.

namespace ReSidFp;

internal sealed class FilterModelConfig6581 : FilterModelConfig
{
    internal const double VfTrRatio = 1.07;
    internal double WlSnake => 1.0 / 115.0;
    private const double VoltageSkew = 1.015;
    private const double StandardCap = 470e-12;
    private const int DacBits = 11;

    // Measured at CAP1B/CAP1A on a MOS 6581R4AR 0687 14.
    private static Spline.Point[] OpampVoltages() =>
    [
        new(0.81, 10.31), new(2.40, 10.31), new(2.60, 10.30), new(2.70, 10.29),
        new(2.80, 10.26), new(2.90, 10.17), new(3.00, 10.04), new(3.10, 9.83),
        new(3.20, 9.58), new(3.30, 9.32), new(3.50, 8.69), new(3.70, 8.00),
        new(4.00, 6.89), new(4.40, 5.21), new(4.54, 4.54), new(4.60, 4.19),
        new(4.80, 3.00), new(4.90, 2.30), new(4.95, 2.03), new(5.00, 1.88),
        new(5.05, 1.77), new(5.10, 1.69), new(5.20, 1.58), new(5.40, 1.44),
        new(5.60, 1.33), new(5.80, 1.26), new(6.00, 1.21), new(6.40, 1.12),
        new(7.00, 1.02), new(7.50, 0.97), new(8.50, 0.89), new(10.00, 0.81),
        new(10.31, 0.81)
    ];

    private static double[] ResonanceGains()
    {
        var gains = new double[16];
        for (int i = 0; i < gains.Length; ++i)
            gains[i] = (~i & 15) / 8.0;
        return gains;
    }

    private sealed class Tables6581 : Tables
    {
        internal readonly ushort[] VcrNVg = new ushort[1 << 16];
        internal readonly double[] VcrNIdsTerm = new double[1 << 16];
        internal readonly double[] CutoffDac = new double[1 << DacBits];

        internal Tables6581()
            : base(12.0 * VoltageSkew, 1.31, OpampVoltages(), 8.0 / (6.0 * VfTrRatio), 12.0, ResonanceGains())
        {
            var dac = new Dac(DacBits);
            dac.KinkedDac(ChipModel.Mos6581);
            for (int i = 0; i < CutoffDac.Length; ++i)
                CutoffDac[i] = dac.GetOutput(i);

            var envDac = new Dac(8);
            envDac.KinkedDac(ChipModel.Mos6581);
            for (int i = 0; i < VoiceDc.Length; ++i)
                VoiceDc[i] = 5.0 * VoltageSkew + 0.2143 * envDac.GetOutput(i);

            // EKV current term before the per-chip transconductance multiplier.
            const double characteristicCurrent = (2.0 * Ut * Ut) * 9.0;
            double n15 = Norm * short.MaxValue;
            double nIs = n15 * 1.0e-6 / StandardCap * characteristicCurrent;
            double inverseScale = 1.0 / (N16 * 2.0 * Ut);
            double nVddt = N16 * (Vddt - Vmin);
            for (int i = 0; i < VcrNVg.Length; ++i)
            {
                VcrNVg[i] = ToUInt16(nVddt - Math.Sqrt((uint)i << 16));
                double logTerm = double.LogP1(Math.Exp((i + short.MinValue) * inverseScale));
                VcrNIdsTerm[i] = nIs * logTerm * logTerm;
            }
        }
    }

    private static readonly Lazy<Tables6581> Shared = new(static () => new Tables6581());
    private readonly Tables6581 tables;
    private CapsType caps = CapsType.Pf470;
    private double vcrMultiplier;

    internal FilterModelConfig6581() : base(Shared.Value, 1.5, StandardCap, 20e-6)
    {
        tables = Shared.Value;
        UpdateParameters();
    }

    internal ushort GetVcrNVg(int i) => tables.VcrNVg[i];
    internal ushort GetVcrNIdsTerm(int i) => ToUInt16(tables.VcrNIdsTerm[i] * vcrMultiplier);

    internal void SetFilterRange(double adjustment)
    {
        double newUCox = (1.0 + 39.0 * Math.Clamp(adjustment, 0.0, 1.0)) * 1.0e-6;
        if (Math.Abs(UCox - newUCox) < 1e-12)
            return;
        UCox = newUCox;
        UpdateParameters();
    }

    internal void SetCaps(CapsType type)
    {
        if (caps == type)
            return;
        caps = type;
        UpdateParameters();
    }

    private void UpdateParameters()
    {
        CalcCurrentFactorCoeff();
        double scale = caps switch
        {
            CapsType.Pf2200 => StandardCap / 2200e-12,
            CapsType.Pf330 => StandardCap / 330e-12,
            _ => 1.0
        };
        CurrentFactorCoeff *= scale;
        vcrMultiplier = UCox * scale;
    }

    internal ushort[] GetDac(double adjustment)
    {
        double zero = 7.15 + 2.0 * adjustment - 1.0;
        var cutoff = new ushort[1 << DacBits];
        for (int i = 0; i < cutoff.Length; ++i)
            cutoff[i] = GetNormalizedValue(zero + tables.CutoffDac[i] * 2.63);
        return cutoff;
    }
}
