// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libresidfp v1.3.1 src/FilterModelConfig.h and .cpp.
// Copyright 2011-2024 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004,2010 Dag Lem
// Distributed without warranty. See the accompanying GNU General Public License.

namespace ReSidFp;

/// <summary>Shared circuit tables and per-chip integrator settings.</summary>
internal abstract class FilterModelConfig
{
    // Thermal voltage at 27 degrees Celsius.
    internal const double Ut = (1.380649e-23 * (27.0 + 273.15)) / 1.602176634e-19;
    internal static int SummerOffset(int i) => (i * (i + 3) / 2) << 16;
    internal static int MixerOffset(int i) => i == 0 ? 0 : 1 + ((i * (i - 1) / 2) << 16);

    // Match the native truncation and 16-bit wrapping even with checked builds.
    protected static ushort ToUInt16(double value) => unchecked((ushort)(int)value);

    /// <summary>
    /// The derived models publish one of these via Lazy after all workers finish.
    /// The arrays are used read-only by the audio path.
    /// </summary>
    protected class Tables
    {
        internal readonly ushort[] Mixer = new ushort[MixerOffset(8)];
        internal readonly ushort[] Summer = new ushort[SummerOffset(5)];
        internal readonly ushort[] Volume = new ushort[16 << 16];
        internal readonly ushort[] Resonance = new ushort[16 << 16];
        internal readonly ushort[] OpampRev = new ushort[1 << 16];
        internal readonly double[] VoiceDc = new double[256];
        internal readonly double Vddt, Vth, Vmin, Denorm, Norm, N16;

        internal Tables(double vdd, double vth, Spline.Point[] voltages,
            double mixerRatio, double volumeDivisor, double[] resonanceGains)
        {
            Vddt = vdd - vth;
            Vth = vth;
            Vmin = voltages[0].X;
            double vmax = Math.Max(Vddt, voltages[0].Y);
            Denorm = vmax - Vmin;
            Norm = 1.0 / Denorm;
            N16 = Norm * ushort.MaxValue;

            var scaled = new Spline.Point[voltages.Length];
            for (int i = 0; i < voltages.Length; ++i)
            {
                Spline.Point p = voltages[i];
                scaled[i] = new Spline.Point(N16 * (p.X - p.Y) / 2.0 + 32768.0, N16 * (p.X - Vmin));
            }
            var inverse = new Spline(scaled);
            for (int x = 0; x < OpampRev.Length; ++x)
            {
                double input = inverse.Evaluate(x).X;
                OpampRev[x] = input > 0.0 ? ToUInt16(input) : (ushort)0;
            }

            // Only rows are independent. Within each row the Newton solver uses
            // its previous root, so the input order must remain sequential.
            Parallel.For(0, 5 + 8 + 16 + 16, row =>
            {
                var amp = new OpAmp(voltages, Vddt, Vmin, vmax);
                if (row < 5)
                {
                    int inputs = row + 2;
                    BuildRow(amp, Summer.AsSpan(SummerOffset(row), inputs << 16), inputs, inputs);
                }
                else if (row < 13)
                {
                    int inputs = row - 5;
                    int size = inputs == 0 ? 1 : inputs << 16;
                    BuildRow(amp, Mixer.AsSpan(MixerOffset(inputs), size), inputs * mixerRatio, Math.Max(inputs, 1));
                }
                else if (row < 29)
                {
                    int setting = row - 13;
                    BuildRow(amp, Volume.AsSpan(setting << 16, 1 << 16), setting / volumeDivisor, 1);
                }
                else
                {
                    int setting = row - 29;
                    BuildRow(amp, Resonance.AsSpan(setting << 16, 1 << 16), resonanceGains[setting], 1);
                }
            });
        }

        private void BuildRow(OpAmp amp, Span<ushort> row, double gain, int divisor)
        {
            double inverseScale = 1.0 / N16;
            double inverseDivisor = 1.0 / divisor;
            amp.Reset();
            for (int i = 0; i < row.Length; ++i)
            {
                double input = Vmin + i * inverseScale * inverseDivisor;
                row[i] = ToUInt16(N16 * (amp.Solve(gain, input) - Vmin));
            }
        }
    }

    private readonly Tables tables;
    private readonly double voiceVoltageRange;
    private readonly double capacitance;
    protected double UCox;
    protected double CurrentFactorCoeff;

    protected FilterModelConfig(Tables tables, double voiceVoltageRange, double capacitance, double uCox)
    {
        this.tables = tables;
        this.voiceVoltageRange = voiceVoltageRange;
        this.capacitance = capacitance;
        UCox = uCox;
        CalcCurrentFactorCoeff();
    }

    // All per-chip settings are value fields. Only immutable lookup tables are shared.
    internal FilterModelConfig Copy() => (FilterModelConfig)MemberwiseClone();

    protected void CalcCurrentFactorCoeff() =>
        CurrentFactorCoeff = tables.Denorm * (UCox / 2.0 * 1.0e-6 / capacitance);

    internal ushort[] Mixer => tables.Mixer;
    internal ushort[] Summer => tables.Summer;
    internal ushort[] Volume => tables.Volume;
    internal ushort[] Resonance => tables.Resonance;
    internal double Vddt => tables.Vddt;
    internal double Vth => tables.Vth;
    internal double N16 => tables.N16;
    internal ushort NVmin => ToUInt16(N16 * tables.Vmin);
    internal ushort GetOpampRev(int i) => tables.OpampRev[i];
    internal ushort GetNormalizedValue(double value) => ToUInt16(N16 * (value - tables.Vmin));
    internal ushort GetNormalizedCurrentFactor(int bits, double wl) => ToUInt16((1 << bits) * CurrentFactorCoeff * wl);
    internal int GetNormalizedVoice(float value, byte env) =>
        GetNormalizedValue(value * voiceVoltageRange + tables.VoiceDc[env]);
}
