// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.CompilerServices;
using SidPlayFp;
using SidPlayFp.C64;
using SidPlayFp.Opl;

namespace Checks;

internal static class PlayerChecks
{
    internal static void Run()
    {
        var tune = SidTune.Parse(PlayerFiles.Make(4, chips: 3, flags: 0x94));
        var trace = new List<(long Time, int Chip, byte Offset, byte Value)>();
        PlaybackOptions options = new() { Stereo = true, SidWrite = (t, c, r, v) => trace.Add((t, c, r, v)) };
        var first = new SidPlayer(tune, 500, options);
        Check(first.Song == tune.StartSong && first.DriverAddress == 0x400);
        Check(first.GetSidModel(0) == SidModel.Mos6581 && first.GetSidModel(1) == SidModel.Mos8580);
        Check(first.GetSidModel(2) == SidModel.Mos6581);
        Check(first.Channels == 2 && first.SampleRate == 48000 && first.Model == C64Model.Pal);
        Check(first.Play(0) == 0 && first.MixedSamples.IsEmpty);
        long start = first.Clock;
        var expected = new List<short>();
        for (int i = 0; i < 5; i++)
        {
            int frames = first.Play();
            Check(frames > 0 && first.MixedSamples.Length == frames * 2);
            Check(first.GetChipSamples(2).Length == frames);
            expected.AddRange(first.MixedSamples);
        }
        Check(first.Clock > start && trace.Count > 30 && trace[0].Time > start);
        Check(trace[0].Offset == 0x18 && trace[0].Value == 15);
        for (int i = 1; i < trace.Count; i++) Check(trace[i].Time >= trace[i - 1].Time);
        Check(trace.Select(t => t.Chip).Distinct().Count() == 3);
        Check(first.GetSidStatus(0)[4] == 0x21);
        Check(expected.Max() - expected.Min() > 1000);

        var second = new SidPlayer(tune, options: options with { SidWrite = null });
        var pcm = new short[expected.Count];
        second.Read([]);
        second.Read(pcm.AsSpan(0, 2));
        Reject<InvalidOperationException>(() => second.Play());
        Reject<InvalidOperationException>(() => second.GetChipBuffer(0).Clear());
        Reject<InvalidOperationException>(() => second.OplBuffer.Clear());
        Reject<ArgumentException>(() => second.Read(new short[1]));
        second.Read(pcm.AsSpan(2, 1024));
        second.Read(pcm.AsSpan(1026));
        Check(expected.SequenceEqual(pcm));
        Check(second.Clock == first.Clock);
        Check(first.Play(50000) == second.Play(SidPlayer.MaxEvents));
        Check(first.MixedSamples.SequenceEqual(second.MixedSamples));

        using (var fmOnly = new SidPlayer(SidTune.Parse(PlayerFiles.Make(2, fm: true)),
            options: new() { Engine = SidEngine.None, ForceOpl = true }))
        {
            Check(fmOnly.InstalledOpl && fmOnly.Play(9300) == 0);
            Check(fmOnly.OplBuffer.Length > 0 && fmOnly.OplBuffer.SequenceEqual(fmOnly.MixedSamples));
            fmOnly.OplBuffer[0] = 12345;
            Span<short> edited = stackalloc short[1];
            Check(fmOnly.Mix(edited, 1) == 1 && edited[0] == 12345);
        }

        Reject<ArgumentOutOfRangeException>(() => new SidPlayer(tune, options: new() { PowerOnDelay = 65536 }));
        Reject<ArgumentOutOfRangeException>(() => new SidPlayer(tune, options: new() { SampleRate = 7999 }));
        Reject<ArgumentException>(() => new SidPlayer(tune, options: new() { KernalRom = new byte[8191] }));
        Reject<ArgumentOutOfRangeException>(() => new SidPlayer(tune, options: new() { OplModel = OplModel.Y8950 }));
        Reject<ArgumentOutOfRangeException>(() => new SidPlayer(tune, options:
            new() { Engine = SidEngine.SidLite, SampleRate = 48001 }));
        Check(first.OplModel == null && first.OplSamples.IsEmpty && first.GetSidLiteLevel(0) == null);
        Expansion();
        Reject<InvalidDataException>(() => new SidPlayer(SidTune.Parse(PlayerFiles.Make(2, load: 0xff00))));
        Reject<InvalidDataException>(() => new SidPlayer(SidTune.Parse(PlayerFiles.Make(2, page: 0xff))));

        // Deliberate halt in init should be reported to the host, never spin.
        byte[] bad = PlayerFiles.Make(2);
        bad[126] = 0x02;
        var jam = new SidPlayer(SidTune.Parse(bad));
        Reject<CpuHaltException>(() => jam.Play());
        Memory();
    }

    private static void Expansion()
    {
        var writes = new List<(long Time, byte Address, byte Value)>();
        var tune = SidTune.Parse(PlayerFiles.Make(5, flags: 0x824, chips: 2, fm: true));
        PlaybackOptions cfg = new()
        {
            Engine = SidEngine.SidLite, Stereo = true,
            OplWrite = (t, a, v) => writes.Add((t, a, v))
        };
        var player = new SidPlayer(tune, options: cfg);
        Check(player.Engine == SidEngine.SidLite && player.OplModel == OplModel.Ym3812);
        Check(player.GetSidLiteLevel(0).HasValue && player.ChipCount == 2);
        List<short> expected = [];
        for (int i = 0; i < 4; ++i)
        {
            int n = player.Play();
            Check(n > 0 && player.OplSamples.Length == n && player.GetChipSamples(1).Length == n);
            Check(player.OplSamples.ContainsAnyExcept((short)0));
            expected.AddRange(player.MixedSamples);
        }
        Check(writes.Count >= 14 && writes[0].Address == 1 && writes[0].Value == 32);
        Check(player.GetSidStatus(0)[2] == 0x71);
        for (int i = 1; i < writes.Count; i++) Check(writes[i].Time > writes[i - 1].Time);
        var stream = new SidPlayer(tune, options: cfg with { OplWrite = null });
        var actual = new short[expected.Count];
        stream.Read(actual.AsSpan(0, 62));
        stream.Read(actual.AsSpan(62, 2560));
        stream.Read(actual.AsSpan(2622));
        Check(expected.SequenceEqual(actual));
    }

    private static void Memory()
    {
        byte[] basic = new byte[8192], kernel = new byte[8192], chars = new byte[4096];
        basic[0] = 0x91;
        kernel[0] = 0x92;
        chars[0] = 0x93;
        var machine = new C64Machine(SidTune.Parse(PlayerFiles.Make(2, load: 0x400)), 1,
            new PlaybackOptions { KernalRom = kernel, BasicRom = basic, CharacterRom = chars });
        Check(machine.DriverAddress == 0x700);
        Check(kernel[0x1ffc] == 0 && basic[0x7ae] == 0);
        machine.Write(0xa000, 1);
        machine.Write(0xe000, 2);
        machine.Write(0xd800, 0xab);
        Check(machine.Read(0xa000) == 0x91 && machine.Read(0xe000) == 0x92);
        Check(machine.Read(0xd800) == 11);
        machine.Write(1, 0x33);
        machine.Write(0xd000, 3);
        Check(machine.Read(0xd000) == 0x93);
        machine.Write(1, 0x30);
        Check(machine.Read(0xa000) == 1 && machine.Read(0xe000) == 2 && machine.Read(0xd000) == 3);
        machine.Write(1, 0x37);
        machine.Write(0xd7e3, 0x45);
        Check(machine.Chips[0].Registers[3] == 0x45);
        machine.Write(0xdc04, 0x21);
        machine.Write(0xdc05, 0x43);
        // A stopped timer loads from its latch on a later Phi1. The last direct
        // write saw the previous count ($FFFF). Mirrored writes leave it intact.
        machine.Play(12);
        Check(machine.Read(0xdc04) == 0x21 && machine.Read(0xdc05) == 0x43);
        machine.Write(0xdc14, 0x65);
        machine.Write(0xdc15, 0x87);
        machine.Play(12);
        Check(machine.TimerA == 0xffff && machine.Read(0xdc04) == 0x65 && machine.Read(0xdc05) == 0x87);
    }

    private static void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? expression = null)
    {
        if (!ok) throw new InvalidOperationException(expression);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
