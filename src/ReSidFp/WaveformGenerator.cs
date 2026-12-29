// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libresidfp v1.3.1, src/WaveformGenerator.h and .cpp, 2026-12-29.
// Copyright 2011-2025 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004,2010 Dag Lem <resid@nimrod.no>

namespace ReSidFp;

/// <summary>
/// One SID oscillator. Wire the three voices into a ring and install the chip's
/// waveform tables before use. Clock all three voices before synchronizing them.
/// </summary>
internal sealed class WaveformGenerator
{
    // Warm-chip measurements in SID cycles. Both decay processes vary with temperature.
    private const int FloatingOutputTtl6581R3 = 54_000;
    private const int FloatingOutputFade6581R3 = 1_400;
    private const int FloatingOutputTtl8580R5 = 800_000;
    private const int FloatingOutputFade8580R5 = 50_000;
    private const int ShiftRegisterReset6581R3 = 50_000;
    private const int ShiftRegisterFade6581R3 = 15_000;
    private const int ShiftRegisterReset8580R5 = 986_000;
    private const int ShiftRegisterFade8580R5 = 314_300;

    // The shift register is stored in reverse bit order. These eight taps
    // drive DAC bits 11..4 and can be pulled low by a combined waveform.
    private const uint ShiftMask = ~(
        (1u << 2) | (1u << 4) | (1u << 8) | (1u << 11) |
        (1u << 13) | (1u << 17) | (1u << 20) | (1u << 22));

    private short[][] _waveformModels = [];
    private short[][] _pulldownModels = [];
    private short[] _wave = [];
    private short[]? _pulldown;
    private WaveformGenerator _prevVoice = null!;
    private WaveformGenerator _nextVoice = null!;

    private uint _pw;
    private uint _shiftRegister;
    private uint _shiftLatch;
    private int _shiftPipeline;
    private uint _ringMsbMask;
    private uint _noNoise;
    private uint _noiseOutput;
    private uint _noNoiseOrNoiseOutput;
    private uint _noPulse;
    private uint _pulseOutput;
    private uint _waveformOutput;
    private uint _accumulator = 0x555555;
    private uint _freq;
    private uint _triSawPipeline = 0x555;
    private uint _osc3;
    private int _shiftRegisterReset;
    private int _floatingOutputTtl;
    private int _waveform;
    private bool _test;
    private bool _sync;
    private bool _testOrReset;
    private bool _msbRising;
    private bool _is6581;
    private bool _strongPS;
    private bool _msbPulldown;

    public void SetWaveformModels(short[][] models) => _waveformModels = models;
    public void SetPulldownModels(short[][] models) => _pulldownModels = models;
    public void SetStrongPS(bool strongPS) => _strongPS = strongPS;
    public void SetModel(bool is6581) => _is6581 = is6581;

    public void SetOtherWaveforms(WaveformGenerator prev, WaveformGenerator next)
    {
        _prevVoice = prev;
        _nextVoice = next;
    }

    internal WaveformGenerator CopyDetached()
    {
        // Share the read-only tables and their selected rows. Disconnect both
        // sync and ring modulation until DigitalSid wires the new voice ring.
        var copy = (WaveformGenerator)MemberwiseClone();
        copy.SetOtherWaveforms(copy, copy);
        return copy;
    }

    public byte ReadOsc() => (byte)(_osc3 >> 4);
    public uint ReadAccumulator() => _accumulator;
    public uint ReadFreq() => _freq;
    public bool ReadTest() => _test;
    public bool ReadFollowingVoiceSync() => _nextVoice._sync;

    internal bool Transfer(NativeState state, int i)
    {
        int j = i * 4;
        state.Field(36 + j, ref _pw);
        state.Field(48 + j, ref _shiftRegister);
        state.Field(60 + j, ref _shiftLatch);
        state.Field(72 + j, ref _ringMsbMask);
        state.Field(84 + j, ref _noNoise);
        state.Field(96 + j, ref _noiseOutput);
        state.Field(108 + j, ref _noNoiseOrNoiseOutput);
        state.Field(120 + j, ref _noPulse);
        state.Field(132 + j, ref _pulseOutput);
        state.Field(144 + j, ref _waveformOutput);
        state.Field(156 + j, ref _accumulator);
        state.Field(168 + j, ref _freq);
        state.Field(180 + j, ref _triSawPipeline);
        state.Field(192 + j, ref _osc3);
        state.Field(204 + j, ref _shiftPipeline);
        state.Field(216 + j, ref _shiftRegisterReset);
        state.Field(228 + j, ref _floatingOutputTtl);
        state.Flag(240 + i, ref _test);
        state.Flag(243 + i, ref _sync);
        state.Flag(246 + i, ref _testOrReset);
        state.Flag(249 + i, ref _msbRising);
        state.Flag(252 + i, ref _strongPS);
        state.Flag(255 + i, ref _msbPulldown);
        byte waveform = (byte)_waveform;
        state.Field(258 + i, ref waveform);
        if (state.Reading)
        {
            NativeState.Require(waveform < 16 && _pw < 4096 && _waveformOutput < 4096 &&
                _triSawPipeline < 4096 && _osc3 < 4096 && _freq <= ushort.MaxValue &&
                _shiftLatch <= 0x7fffff && _shiftRegister <= 0x7fffff &&
                _shiftRegisterReset >= 0 && _floatingOutputTtl >= 0 &&
                _noiseOutput < 4096 && _noNoiseOrNoiseOutput < 4096 &&
                _accumulator <= 0xffffff && _shiftPipeline is >= 0 and <= 2);
            _waveform = waveform;
            SelectTables();
        }
        return _strongPS;
    }

    public void WriteFreqLo(byte value) => _freq = (_freq & 0xff00) | value;
    public void WriteFreqHi(byte value) => _freq = ((uint)value << 8) | (_freq & 0xff);
    public void WritePwLo(byte value) => _pw = (_pw & 0xf00) | value;
    public void WritePwHi(byte value) => _pw = (((uint)value << 8) & 0xf00) | (_pw & 0xff);

    public void WriteControlReg(byte control)
    {
        int previousWaveform = _waveform;
        bool previousTest = _test;
        _waveform = control >> 4;
        _test = (control & 0x08) != 0;
        _sync = (control & 0x02) != 0;

        // Ring modulation substitutes the triangle MSB only when saw is off.
        _ringMsbMask = (control & 0x24) == 0x04 ? 0x800000u : 0;

        if (_waveform != previousWaveform)
        {
            SelectTables();

            _noNoise = (_waveform & 8) != 0 ? 0 : 0xfffu;
            _noNoiseOrNoiseOutput = _noNoise | _noiseOutput;
            _noPulse = (_waveform & 4) != 0 ? 0 : 0xfffu;
            if (_waveform == 0)
                _floatingOutputTtl = _is6581 ? FloatingOutputTtl6581R3 : FloatingOutputTtl8580R5;

            _msbPulldown = _is6581 && (_waveform & 2) != 0 && !(_strongPS && _waveform == 6);
        }

        if (_test == previousTest)
            return;

        if (_test)
        {
            _accumulator = 0;
            _shiftPipeline = 0;
            _shiftLatch = _shiftRegister;
            _shiftRegisterReset = _is6581 ? ShiftRegisterReset6581R3 : ShiftRegisterReset8580R5;
        }
        else
        {
            // Releasing TEST completes the pending noise shift.
            ShiftPhase2(previousWaveform, _waveform);
        }
    }

    private void SelectTables()
    {
        _wave = _waveformModels[_waveform & 3];
        _pulldown = (_waveform & 7) switch
        {
            3 => _pulldownModels[0],
            4 when (_waveform & 8) != 0 => _pulldownModels[4],
            5 => _pulldownModels[1],
            6 => _pulldownModels[2],
            7 => _pulldownModels[3],
            _ => null
        };
    }

    public void Reset()
    {
        // The accumulator and the 8580 triangle/saw pipeline survive reset.
        _freq = 0;
        _pw = 0;
        _msbRising = false;
        _waveform = 0;
        _osc3 = 0;
        _test = false;
        _sync = false;
        _strongPS = false;
        _msbPulldown = false;
        _wave = _waveformModels.Length > 0 ? _waveformModels[0] : [];
        _pulldown = null;
        _ringMsbMask = 0;
        _noNoise = 0xfff;
        _noPulse = 0xfff;
        _pulseOutput = 0xfff;
        _shiftRegisterReset = 0;
        _shiftRegister = 0x7fffff;

        // Releasing RESET clocks the shift register once.
        _testOrReset = true;
        _shiftLatch = _shiftRegister;
        ShiftPhase2(0, 0);
        _shiftPipeline = 0;
        _waveformOutput = 0;
        _floatingOutputTtl = 0;
    }

    public void Clock()
    {
        if (_test)
        {
            if (_shiftRegisterReset != 0 && --_shiftRegisterReset == 0)
            {
                ShiftRegisterBitfade();
                _shiftLatch = _shiftRegister;
                SetNoiseOutput();
            }

            _testOrReset = true;
            _pulseOutput = 0xfff;
            return;
        }

        uint oldAccumulator = _accumulator;
        _accumulator = (_accumulator + _freq) & 0xffffff;
        uint risingBits = ~oldAccumulator & _accumulator;
        _msbRising = (risingBits & 0x800000) != 0;

        // Bit 19 starts a two-cycle shift. The first cycle captures the
        // register and the second applies feedback to the captured value.
        if ((risingBits & 0x080000) != 0)
        {
            _shiftPipeline = 2;
        }
        else if (_shiftPipeline != 0)
        {
            if (--_shiftPipeline == 0)
            {
                ShiftPhase2(_waveform, _waveform);
            }
            else
            {
                _testOrReset = false;
                _shiftLatch = _shiftRegister;
            }
        }
    }

    public void Synchronize()
    {
        // A source synchronized on its own rising edge cannot reset the next voice.
        if (_msbRising && _nextVoice._sync && !(_sync && _prevVoice._msbRising))
            _nextVoice._accumulator = 0;
    }

    /// <summary>Latch OSC3 and return the 12-bit DAC input once per output cycle.</summary>
    public uint Output()
    {
        if (_waveform != 0)
        {
            uint index = (_accumulator ^ (~_prevVoice._accumulator & _ringMsbMask)) >> 12;
            uint wave = (uint)_wave[index];
            uint mask = (_noPulse | _pulseOutput) & _noNoiseOrNoiseOutput;
            _waveformOutput = wave & mask;
            if (_pulldown != null)
                _waveformOutput = (uint)_pulldown[_waveformOutput];

            // On the 8580, OSC3 observes the preceding triangle/saw value.
            if (!_is6581 && (_waveform & 3) != 0)
            {
                _osc3 = _triSawPipeline & mask;
                if (_pulldown != null)
                    _osc3 = (uint)_pulldown[_osc3];
                _triSawPipeline = wave;
            }
            else
            {
                _osc3 = _waveformOutput;
            }

            if (_msbPulldown && (_waveformOutput & 0x800) == 0)
            {
                _msbRising = false;
                _accumulator &= 0x7fffff;
            }

            WriteShiftRegister();
        }
        else if (_floatingOutputTtl != 0 && --_floatingOutputTtl == 0)
        {
            WaveBitfade();
        }

        // The pulse comparator takes effect on the following cycle.
        _pulseOutput = (_accumulator >> 12) >= _pw ? 0xfffu : 0;
        return _waveformOutput;
    }

    private bool DoWriteback(int oldWaveform, int newWaveform)
    {
        // Transition exceptions measured by the upstream noise-writeback tests.
        if (oldWaveform <= 8 || newWaveform < 8)
            return false;
        if (newWaveform == 8 && oldWaveform != 0xf)
            return false;
        if (_is6581 && (((oldWaveform & 3) == 1 && (newWaveform & 3) == 2) ||
                        ((oldWaveform & 3) == 2 && (newWaveform & 3) == 1)))
            return false;
        return oldWaveform != 0xc && newWaveform != 0xc;
    }

    private static uint GetNoiseWriteback(uint output) =>
        ((output & (1u << 11)) >> 9) |
        ((output & (1u << 10)) >> 6) |
        ((output & (1u << 9)) >> 1) |
        ((output & (1u << 8)) << 3) |
        ((output & (1u << 7)) << 6) |
        ((output & (1u << 6)) << 11) |
        ((output & (1u << 5)) << 15) |
        ((output & (1u << 4)) << 18);

    private void ShiftPhase2(int oldWaveform, int newWaveform)
    {
        if (DoWriteback(oldWaveform, newWaveform))
            _shiftLatch = (_shiftRegister & ShiftMask) | GetNoiseWriteback(_waveformOutput);

        // Bit 0 = (bit 22 OR latched TEST/RESET) XOR bit 17, in reverse storage order.
        uint bit22 = ((_testOrReset ? 1u : 0u) | _shiftLatch) << 22;
        uint bit0 = (bit22 ^ (_shiftLatch << 17)) & (1u << 22);
        _shiftRegister = (_shiftLatch >> 1) | bit0;
        SetNoiseOutput();
    }

    private void WriteShiftRegister()
    {
        if (_waveform <= 8)
            return;

        if (_shiftPipeline != 1 && !_test)
        {
            _shiftRegister &= ShiftMask | GetNoiseWriteback(_waveformOutput);
            _noiseOutput &= _waveformOutput;
        }
        else
        {
            // During phase 1 the waveform output drives the floating taps.
            _noiseOutput = _waveformOutput;
        }

        _noNoiseOrNoiseOutput = _noNoise | _noiseOutput;
    }

    private void SetNoiseOutput()
    {
        _noiseOutput =
            ((_shiftRegister & (1u << 2)) << 9) |
            ((_shiftRegister & (1u << 4)) << 6) |
            ((_shiftRegister & (1u << 8)) << 1) |
            ((_shiftRegister & (1u << 11)) >> 3) |
            ((_shiftRegister & (1u << 13)) >> 6) |
            ((_shiftRegister & (1u << 17)) >> 11) |
            ((_shiftRegister & (1u << 20)) >> 15) |
            ((_shiftRegister & (1u << 22)) >> 18);
        _noNoiseOrNoiseOutput = _noNoise | _noiseOutput;
    }

    private void WaveBitfade()
    {
        _waveformOutput &= _waveformOutput >> 1;
        _osc3 = _waveformOutput;
        if (_waveformOutput != 0)
            _floatingOutputTtl = _is6581 ? FloatingOutputFade6581R3 : FloatingOutputFade8580R5;
    }

    private void ShiftRegisterBitfade()
    {
        _shiftRegister |= (_shiftRegister >> 1) | 0x400000;
        if (_shiftRegister != 0x7fffff)
            _shiftRegisterReset = _is6581 ? ShiftRegisterFade6581R3 : ShiftRegisterFade8580R5;
    }
}
