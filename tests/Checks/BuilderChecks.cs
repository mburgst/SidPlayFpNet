// SPDX-License-Identifier: GPL-2.0-or-later
// Software SID builders and c64sid/sidemu bank behavior, 2026-12-29.
using ReSidFp;
using SidPlayFp;
using SidPlayFp.C64;

namespace Checks;

internal static class BuilderChecks
{
    internal static void Run()
    {
        Standalone();
        const double frequency = 4433618.75 * 4 / 18;
        var scheduler = new EventScheduler();
        var chip = new SidChip(0xd400, SidModel.Mos8580, SidPan.Center);
        (long Time, int Index, byte Offset, byte Data) last = default;
        var options = new PlaybackOptions
        {
            Sampling = SamplingMethod.Decimate,
            SidWrite = (t, i, r, v) => last = (t, i, r, v)
        };

        SidDevice Attach(SidBuilder builder, int index = 0)
        {
            var device = builder.Lock(index, chip, chip.Model, frequency, options, scheduler);
            device.Reset();
            return device;
        }

        using var fp = new ReSidFpBuilder("Test");
        using var lite = new SidLiteBuilder();
        var first = Attach(fp);
        Check(fp.Name == "Test" && fp.UsedDevices == 1 && fp.Error == "N/A", "builder identity");
        Check(first.Registers[0x18] == 0 && first.Read(0, 0) == 15 && last == default, "internal reset volume");

        // A read of a write-only register exposes the actual bus value on reSIDfp.
        for (int voice = 0; voice < 3; voice++)
        {
            byte control = (byte)(4 + 7 * voice);
            first.Mute(voice, true);
            first.Write(7, control, 0xff);
            Check(first.Read(7, 0) == 0x0e, "preserve test/ring/sync");
            Check(first.Registers[control] == 0xff && last == (7L, 0, control, (byte)0xff), "unmodified CPU write");
            first.Mute(voice, false);
            first.Write(7, control, 0x41);
            Check(first.Read(7, 0) == 0x41, "unmute");
        }
        first.Filter(false);
        first.Mute(3, true);
        first.Reset();
        Check(first.Registers.AsSpan().IndexOfAnyExcept((byte)0) < 0, "clear status on reset");
        first.Write(0, 0x17, 0x5f);
        Check(first.Read(0, 0) == 0x50, "filter mask survives reset");
        first.Write(0, 0x18, 0x80);
        Check(first.Read(0, 0) == 0x8f, "sample mask survives reset");
        lite.Unlock(first);
        Check(fp.UsedDevices == 1, "foreign unlock");
        fp.Unlock(first);
        fp.Unlock(first);
        Check(fp.UsedDevices == 0, "unlock once");

        var a = Attach(fp);
        var b = Attach(fp, 1);
        Check(!ReferenceEquals(a, first), "fresh device on relock");
        fp.NoiseLevel = 0;
        var c = Attach(fp, 2);
        using var defaults = new ReSidFpBuilder();
        var d = Attach(defaults);
        foreach (var device in new[] { a, b, c, d })
        {
            device.Flush(50000); // grow beyond the initial 20 ms
            Check(device.Count > 960, "dynamic sample buffer");
        }
        Check(a.Samples.SequenceEqual(b.Samples) && a.Samples.SequenceEqual(c.Samples), "live and future settings");
        Check(!a.Samples.SequenceEqual(d.Samples), "independent builders");
        fp.EnableOld6581Caps(true);
        Check(fp.Capacitors6581 == CapsType.Pf2200, "legacy capacitors");
        fp.EnableOld6581Caps(false);
        Check(fp.Capacitors6581 == CapsType.Pf470, "standard capacitors");
        fp.UnlockAll([a, d, b, a]);
        Check(fp.UsedDevices == 1 && defaults.UsedDevices == 1, "partial release ignores foreign devices");
        c.BeginBlock();
        c.Flush(51000);
        Check(c.Count > 0, "another player can keep rendering");
        fp.Remove();
        Check(fp.UsedDevices == 0 && fp.NoiseLevel == 0, "remove keeps settings");
        fp.Unlock(Attach(fp));
        fp.Dispose();
        try { Attach(fp); throw new Exception("Disposed builder accepted a device."); }
        catch (ObjectDisposedException) { }

        var small = Attach(lite);
        small.Flush(50000);
        Check(small.Count > 960 && small.LiteLevel is not null, "SIDLite output");
        small.Reset();
        small.Flush(100);
        Check(small.Count is > 0 and < 10, "reset SIDLite access clock");
        lite.Unlock(small);
    }

    private static void Standalone()
    {
        using var fp = new ReSidFpBuilder();
        using var lite = new SidLiteBuilder();
        using var chip = fp.Lock(SidModel.Mos8580);
        lite.Unlock(chip);
        chip.Mute(0, true);
        chip.Write(4, 0xff);
        Check(chip.Registers[4] == 255 && chip.Read(0) == 14 && fp.UsedDevices == 1, "standalone mask");
        int samples = chip.Advance(10000);
        Check(chip.Clock == 10000 && samples > 0 && chip.Samples.Length == samples, "standalone clock");
        chip.Reset();
        Check(chip.Clock == 0 && chip.Samples.IsEmpty, "standalone reset");
        fp.Unlock(chip);
        Check(fp.UsedDevices == 0, "standalone unlock");
        try { chip.Advance(2); throw new Exception("Stale device accepted a clock."); }
        catch (ObjectDisposedException) { }
        using var sid = lite.Lock(SidModel.Mos6581);
        Check(sid.Advance(1000) > 0, "standalone SIDLite");
        lite.Remove();
        try { sid.Write(0, 0); throw new Exception("Stale device accepted a write."); }
        catch (ObjectDisposedException) { }
    }

    private static void Check(bool success, string name)
    {
        if (!success) throw new Exception("Builder check failed: " + name);
    }
}
