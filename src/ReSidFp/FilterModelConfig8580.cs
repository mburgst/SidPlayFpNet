// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libresidfp v1.3.1 src/FilterModelConfig8580.h and .cpp.
// Copyright 2011-2020 Leandro Nini <drfiemost@users.sourceforge.net> (header)
// Copyright 2011-2023 Leandro Nini <drfiemost@users.sourceforge.net> (implementation)
// Copyright 2007-2010 Antti Lankila
// Copyright 2004,2010 Dag Lem
// Distributed without warranty. See the accompanying GNU General Public License.

namespace ReSidFp;

internal sealed class FilterModelConfig8580 : FilterModelConfig
{
    private const double VoltageSkew = 1.01;
    internal const double Vref = 4.75 * VoltageSkew;

    // Measured at CAP1B/CAP1A on a CSG 8580R5 1690 25.
    private static Spline.Point[] OpampVoltages() =>
    [
        new(1.30, 8.91), new(4.76, 8.91), new(4.77, 8.90), new(4.78, 8.88),
        new(4.785, 8.86), new(4.79, 8.80), new(4.795, 8.60), new(4.80, 8.25),
        new(4.805, 7.50), new(4.81, 6.10), new(4.815, 4.05), new(4.82, 2.27),
        new(4.825, 1.65), new(4.83, 1.55), new(4.84, 1.47), new(4.85, 1.43),
        new(4.87, 1.37), new(4.90, 1.34), new(5.00, 1.30), new(5.10, 1.30),
        new(8.91, 1.30)
    ];

    private static double[] ResonanceGains()
    {
        // The low two bits select the feedback resistor in parallel with Rf.
        // The upper two bits select the input resistor. Values are relative to Ri.
        ReadOnlySpan<double> feedback =
        [
            1.4, (1.4 * 15.3) / (1.4 + 15.3), (1.4 * 7.3) / (1.4 + 7.3), (1.4 * 4.7) / (1.4 + 4.7)
        ];
        ReadOnlySpan<double> input = [1.0, 1.4, 2.0, 2.8];
        var gains = new double[16];
        for (int i = 0; i < gains.Length; ++i)
            gains[i] = feedback[i & 3] / input[i >> 2];
        return gains;
    }

    private static readonly Lazy<Tables> Shared = new(static () =>
    {
        var tables = new Tables(9.0 * VoltageSkew, 0.80, OpampVoltages(), 8.0 / 5.0, 16.0, ResonanceGains());
        Array.Fill(tables.VoiceDc, Vref);
        return tables;
    });

    internal FilterModelConfig8580() : base(Shared.Value, 0.24, 22e-9, 100e-6) { }
}
