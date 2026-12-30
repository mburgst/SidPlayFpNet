# SidPlayFpNet

**[Preview releases](https://github.com/mburgst/SidPlayFpNet/releases)** · [Project page](https://mburgst.github.io/projects/sidplayfpnet/) · [All projects](https://mburgst.github.io/)

[![SidPlayFpNet project artwork](https://mburgst.github.io/images/SidPlayFpNet.png)](https://mburgst.github.io/projects/sidplayfpnet/)

[![Build and verify](https://github.com/mburgst/SidPlayFpNet/actions/workflows/checks.yml/badge.svg)](https://github.com/mburgst/SidPlayFpNet/actions/workflows/checks.yml)
[Releases](https://github.com/mburgst/SidPlayFpNet/releases) · [Hardware](docs/USB.md) · [Firmware](docs/FIRMWARE.md) · [Compatibility tests](docs/UPSTREAM.md) · [Contributing](CONTRIBUTING.md)

An independent C# port of [libsidplayfp 3.3.0](https://github.com/libsidplayfp/libsidplayfp/tree/v3.3.0)
and [libresidfp 1.3.1](https://github.com/libsidplayfp/libresidfp/tree/v1.3.1) for .NET 10.

**0.1.0-alpha.10** runs PSID, RSID, MUS/STR, PRG and PC64 programs on an emulated
C64 with reSIDfp or SIDLite and an optional FM Sound Expander. It produces signed
16-bit mono or stereo PCM and reads local HVSC catalogues. The player supports
live controls, shared SID builders and device transports. The public API is still
evolving. MUS/STR playback requires locally provided [guest programs](#mus-and-str-playback).
See the [roadmap](ROADMAP.md) and [component notices](NOTICE.md).

| Local package | What works |
| --- | --- |
| `SidPlayFpNet.SidPlayFp` | PSID v1–5, RSID v2–5, MUS/STR, PRG/C64, P00, Songlengths, STIL, BUGlist, C64 emulation, multi-SID routing, SIDLite, FM OPL, mixer and v5 panning |
| `SidPlayFpNet.ReSidFp` | MOS 6581 and CSG 8580, digital and analog models, 8/11/12-bit DACs, filters, EXT IN, volume, noise, limiter, PCM sampling, in-memory snapshots |
| `SidPlayFpNet.ExSid` | Optional exSID and exSID+ builder, FTDI protocol, threaded and synchronous output |
| `SidPlayFpNet.UsbSid` | Optional USBSID-Pico driver, register streams, onboard playback, multi-board manager and UF2 tools |
| `SidPlayFpNet.SidUsb` | USB bus interfaces and system WinUSB access, referenced by the hardware packages |

The player references the managed ReSidFp package. ReSidFp also works on its own.
The managed build needs only a .NET 10 SDK. No native SID libraries, third-party
NuGet dependencies, platform audio output or C64 ROMs are included. Hardware
access uses WinUSB on Windows or a caller-provided USB bus on other systems.

## Install

Download the five `.nupkg` files from the same
[GitHub release](https://github.com/mburgst/SidPlayFpNet/releases) into a
local directory. In your .NET 10 project, add the package you need from that
directory. A software player needs only the SidPlayFp and ReSidFp packages.

```sh
dotnet package add SidPlayFpNet.SidPlayFp --version 0.1.0-alpha.10 --source ./packages
```

The packages are distributed through GitHub Releases. You can also use
project references or build your own packages from source.

## Build and check

```sh
dotnet build SidPlayFpNet.slnx -c Release
dotnet run --project tests/Checks --no-build -c Release
dotnet pack SidPlayFpNet.slnx -c Release --no-build -o artifacts/packages
```

The check runner returns a nonzero exit code on failure. Tests generate their own inputs.
The [optional comparison](docs/UPSTREAM.md) tests exact PCM, DAC, limiter and filter values
against the pinned C++ code. A normal run uses the recorded output fingerprints.
For long runs with your own collection, the [local HVSC audio comparison](docs/UPSTREAM.md#local-hvsc-audio-comparisons)
checks each engine against C++ and can resume from a private journal.

## Play a SID file

Reference `src/SidPlayFp/SidPlayFp.csproj` or install `SidPlayFpNet.SidPlayFp` from
the local package directory. The following code fills a stereo buffer of 1024 frames.

```csharp
using SidPlayFp;

SidTune tune = SidTune.Load(args[0]);
using var player = new SidPlayer(tune, tune.StartSong, new PlaybackOptions
{
    SampleRate = 48_000, Stereo = true, PowerOnDelay = 0
});
short[] buffer = new short[1024 * player.Channels];
player.Read(buffer);
```

* Keep calling `Read` with whole frames to feed a stream. The player retains partial
  blocks. A tune can loop indefinitely. The host chooses the stopping time. Create
  a fresh instance to repeat a cold start. Use `Load(tune, song)` to change songs.
* For libsidplayfp-style block access, use `int frames = player.Play(20000)` and
  consume `player.MixedSamples` or `player.GetChipSamples(index)` before the next
  block. The budget counts scheduler events and is capped at 20,000. It does not
  specify a sample count. Avoid switching to `Play` while `Read` has a buffered tail.
* `PlaybackOptions.SidWrite` receives the absolute Phi1 clock, chip index, register
  offset and byte. It runs synchronously on the rendering thread. `GetSidStatus`
  returns the last register writes. `Clock` includes the startup interval and any
  buffered frames. Use one player per stream and avoid concurrent calls.
* Defaults are PAL, MOS8521, 8580, 48 kHz, sinc resampling and mono. Tune hints take
  precedence over model defaults. Use `ForceC64Model` and `ForceSidModel` to override.
  The managed default is a fixed power-on delay of zero. For exact comparisons set
  the same explicit value (0–8191) on the C++ side, whose default is randomized.
* The built-in KERNAL stubs suit many tunes. Supply your own `KernalRom` (8192 bytes),
  `BasicRom` (8192) and `CharacterRom` (4096) for programs that need real firmware.
  BASIC RSID, PRG and P00 require at least a BASIC ROM. A CPU halt raises
  `InvalidOperationException` with the opcode and address.

## Player and builder controls

The convenience constructor creates a software builder. To change chip settings
during playback, supply a builder explicitly or access the current `player.Builder`.
The following example uses the two-stage API and a caller-owned output buffer.

```csharp
using SidPlayFp;
using ReSidFp;

using var builder = new ReSidFpBuilder { FilterCurve6581 = 0.45, NoiseLevel = 0 };
using var player = new SidPlayer();
var options = new PlaybackOptions { Builder = builder, Stereo = true };
var tune = SidTune.Load(args[0]);
if (!player.Configure(options) || !player.Load(tune))
    throw new InvalidOperationException(player.Error);

player.Mute(0, 1, true);
player.Filter(0, false);
builder.Capacitors6581 = CapsType.Pf330;
var output = new short[player.GetBufferSize(8000)];
int frames = player.Play(8000);
int samples = player.Mix(output, frames);
Console.WriteLine($"{player.TimeMs} ms, {samples} samples, {player.Info.SpeedString}");
```

* `Configure` applies a `PlaybackOptions` record. A changed native chip or timing
  setting reloads the current song. `Compare` returns true for different native
  settings. A supplied `Builder` overrides `Engine`. Header SID addresses take
  precedence over `SecondSidAddress` and `ThirdSidAddress`. A third address alone
  creates one extra SID. `PlaybackOptions.NativeDefaults` starts with no SID
  builder and randomized power-on delay, matching a fresh C++ SidConfig.
* `GetChipBuffer(index)` and `OplBuffer` provide writable spans after `Play`.
  Edit their contents before calling `Mix` to recompute the mix. Treat them as
  borrowed until the next player operation. `InstalledOpl` reports FM presence.
  With `Engine = SidEngine.None` and an FM expansion, `Play` returns zero SID
  frames. Use `OplBuffer.Length` for the number of FM samples in that block.
  The raw FM length can differ from the length used for concurrent SID mixing.
* `Reset()` restarts the current song using the existing devices, including their
  mute and filter masks. `Load` creates fresh devices. `Load(null)` stops execution
  and retains the locked devices as in 3.3.0. `Unload()` and `Dispose()` immediately
  release this player's devices. A shared builder tracks `UsedDevices`. Call
  `Remove()` only when finished with all attached players. Dispose players first.
* `Mute(chip, voice, true)` mutes voices 0–2 or volume samples on voice 3.
  `Filter(chip, false)` disables filter routing. Both affect subsequent CPU writes.
  The status registers and write observer still show the original bytes. Live changes
  to a builder apply to all its devices, including devices created later. The native
  SID reset clears strong pulse/saw mode. Reapply `StrongPulseSaw` after reset.
* `Info` reports the upstream version and credits, actual SID models, driver address
  and length, ROM descriptions, speed and effective delay including 8000 startup
  iterations. `TimeMs` and `Time` start at CPU release. Select the native random
  delay with `PlaybackOptions.RandomPowerOnDelay`. For reproducibility call
  `SetPowerOnSeed` on an empty player before loading. `ZeroXyHack` affects the next
  load or reset. Set firmware with `SetRoms`, `SetKernal`, `SetBasic` or `SetChargen`.
  Clearing BASIC or character ROM metadata leaves previously installed bytes
  readable, as in the original MMU. Use a new player for a clean machine.
  To trace instructions, call `Debug(true, writer)` before load or reset and
  `Debug(false)` afterwards. The caller owns the writer.
* `TryPlay(events, out frames)` reports false and −1 for a missing tune or CPU halt.
  Check `Error` on failure. The constructor and `Play` retain the throwing API.
  `InitMixer(stereo)` can remix the last block without advancing the machine.
  Consume the buffered tail of `Read` before switching mixers or using `Play`.
  All control and rendering calls on shared devices belong to the same thread.

### Direct devices and custom builders

Use a standalone handle for timed register streams. Each handle has its own
clock. `Dispose()` releases it, as does `builder.Unlock(handle)`.

```csharp
using SidPlayFp;

using var builder = new SidLiteBuilder();
using var device = builder.Lock(SidModel.Mos8580);
device.Write(0x18, 15);
int frames = device.Advance(2000);
ReadOnlySpan<short> pcm = device.Samples;
```

To supply a custom backend, derive from `SidBuilder` and implement `Credits`
and `Create`. Return a fresh `SidPlayFp.C64.SidDevice` for each lock. Implement
`ResetCore`, `ReadCore`, `WriteCore`, `Flush` and any necessary `Release` logic.
Clock arguments are absolute Phi1 times. A software backend appends PCM to the
protected `samples` array and updates `Count`. Return the same number of frames
for every device on a shared timeline. The base class handles masks, register
mirrors, ownership and per-block counts.

### External SID hardware

Reference the appropriate hardware package as of alpha.7. Use
`new ExSidBuilder()` or `new UsbSidBuilder()` with the Windows WinUSB binding.
Both builders still accept custom transports. Use `Play` to advance the machine.
It returns zero PCM frames. The managed protocols have been compared with the
original drivers on simulated devices. Physical timing remains unverified.
See the [hardware guide](docs/USB.md) for examples, board selection,
platform requirements, shutdown behaviour and limits.

## Reusable file loader

Use `SidTuneLoader` for the native load, status and song-selection workflow.
Each load replaces the previous tune. A failed load clears it. Extension lists
are scoped to one loader. Select a song before querying its catalogue length.

```csharp
using SidPlayFp;

var loader = new SidTuneLoader();
if (!loader.Load(args[0]) || loader.Tune is not { } tune)
    throw new InvalidDataException(loader.StatusString);
int song = loader.SelectSong(0);
using var player = new SidPlayer(tune, song);
```

## MUS and STR playback

Parsing, comments, file pairing and fingerprints work without external files.
The original Enhanced Sidplayer guest programs are excluded from this repository
and its packages. For playback, prepare your own local images as described in
[the import guide](docs/UPSTREAM.md#formats-and-catalogues-in-alpha5).

```csharp
using SidPlayFp;

var programs = MusPlayerImages.Load("artifacts/mus");
var tune = SidTune.Load(args[0]).WithMusPlayers(programs);
using var player = new SidPlayer(tune);
```

## SIDLite and FM OPL

The SID engine and the FM expansion are independent. SIDLite emulates the same SID
registers with its own oscillator, envelope and filter algorithms. Compare its audio
with the C++ SIDLite builder. The default engine remains reSIDfp.

```csharp
using SidPlayFp;
using SidPlayFp.Opl;

var tune = SidTune.Parse(File.ReadAllBytes(args[0]));
using var player = new SidPlayer(tune, options: new PlaybackOptions
{
    Engine = SidEngine.SidLite, Stereo = true, SampleRate = 44100,
    OplModel = OplModel.Ym3812
});
int frames = player.Play(8000);
ReadOnlySpan<short> sid = player.GetChipSamples(0);
ReadOnlySpan<short> fm = player.OplSamples;
ReadOnlySpan<short> mix = player.MixedSamples;
```

* SIDLite supports 8,000–48,000 Hz. Its fixed-point sample clock and envelope
  steps match the native implementation. `Sampling` and `DigiBoost` affect only
  reSIDfp. `GetSidLiteLevel(index)` returns a smoothed level or null for reSIDfp.
* PSID v5 and RSID v5 can request FM automatically. Set `ForceOpl = true` for a file
  that accesses the expansion without declaring it. Choose `OplModel.Ym3526` or
  `OplModel.Ym3812` (default). `player.OplModel` is null when no FM chip is installed.
  `OplSamples` contains the separate mono FM input to the mixer and is empty without
  the expansion. FM is centered in stereo. `PlaybackOptions.OplWrite` reports
  the Phi1 clock, selected register and data byte.
* Match the exact sequence of `Play` budgets in native comparisons. Both engines'
  call boundaries matter when using SIDLite or FM. `Read` uses fixed-size emulation
  blocks internally and accepts arbitrary whole-frame destinations.
* For standalone synthesis use `SidPlayFp.SidLite.SidLiteChip` with
  `SetSamplingParameters`, `Write`, `GetOutputCount` and `Clock`, or
  `SidPlayFp.Opl.OplChip` with `WriteRegister`, `WriteIO`, `Render` and
  `CalculateStereo`. The latter also implements Y8950 ADPCM, pan, timers, masks and
  managed snapshots. As in emu8950, restore keeps the destination sample memory
  and resets the rate converter history. Y8950 is a standalone option.
* `OplRateConverter(inputRate, outputRate, channels)` provides emu8950's
  independent converter. Feed a channel with `PutData`, read with `GetData`
  and clear the delay lines with `Reset`. Each read advances one shared phase.

## Render SID register traffic

Reference `src/ReSidFp/ReSidFp.csproj` or the local `SidPlayFpNet.ReSidFp` package.
The following example runs a synthetic register test for exactly 2,000 chip cycles.

```csharp
using ReSidFp;

var sid = new Sid(ChipModel.Mos6581) { NoiseLevel = 0 };
double palClock = (float)(4433618.75 * 4 / 18);
sid.SetSamplingParameters(palClock, SamplingMethod.Resample, 48_000);
sid.Write(0x18, 0x0f);
sid.Write(0x01, 0x80);
sid.Write(0x04, 0x81);

var pcm = new short[sid.GetOutputCount(2000)];
int written = sid.Clock(2000, pcm);
SidState checkpoint = sid.SaveState();
int cycles = sid.Clock(pcm);  // Fill the same buffer and return elapsed clocks.
sid.RestoreState(checkpoint);
```

For interchange with a configured libresidfp 1.3.1 little-endian x64 chip,
allocate `byte[] bytes = new byte[sid.StateSize]`, then call
`sid.SaveState(bytes)` and `sid.RestoreState(bytes)`. Only load trusted states
with matching layouts. The native format omits background noise state and
stores eight bits of filter cutoff. Use the parameterless `SaveState()` for an
exact managed checkpoint. See [state comparisons](docs/UPSTREAM.md#native-states).

* Use `Clock(cycles, destination)` between register writes. The exact sample count depends
  on the current fractional phase. A short buffer is rejected before the state advances.
  Use `Clock(destination)` to fill an audio block. Both accept `Span<short>`.
* `SamplingMethod.Resample` uses two Kaiser-windowed sinc stages with SIMD where available.
  `Decimate` uses linear interpolation. `None` emits one sample per SID clock cycle.
  Configuring a rate replaces the sampling history. Configure the chip before entering
  the rendering loop. The first chip builds the shared circuit tables.
* `FilterCurve6581`, `FilterCurve8580`, `FilterRange6581`, `DacLeakage`, `Offset6581`
  and `DcBlockerResistance` take values from 0 to 1. `Capacitors6581` selects 2200,
  470 or 330 pF. Each chip has its own settings. The default noise level is 5, with
  0 disabling noise and 8 selecting maximum noise. `Input(short)` sets EXT IN.
* A `SidState` is a reusable managed snapshot including filter voltages, both sinc
  histories and noise generator state. It can resume on another instance.
  Native save-state byte buffers are build-specific and are unsupported.
* Advance a chip through one clock path throughout a continuous recording.
  Digital or silent clocking omits the analog and resampling histories.

## Read a tune

Reference `src/SidPlayFp/SidPlayFp.csproj` or the local `SidPlayFpNet.SidPlayFp` package.

```csharp
using SidPlayFp;

SidTune tune = SidTune.Parse(File.ReadAllBytes(args[0]));
int song = tune.StartSong;
Console.WriteLine($"{tune.Chips.Count} SID(s), {tune.Songs} song(s)");
Console.WriteLine($"{tune.Clock}, {tune.GetSongSpeed(song)}, load at ${tune.LoadAddress:X4}");
```

Song numbers start at 1. Chip indices start at 0. The parser owns its data. SID header
strings preserve Latin-1 bytes. MUS comments and P00 titles use the original PETSCII
conversion. Escape control characters before displaying untrusted text. An invalid or
unsupported format raises `InvalidDataException`. Missing files raise file I/O exceptions.

* `SidTune.Load(path)` searches for a matching second file from either MUS or STR.
  Supply a loader returning bytes or null for a virtual directory. Optional extensions
  specify the search order. `SidTune.ParseMus(mus, str)` takes the two images directly.
  `Parse(bytes)` also detects mono MUS and concatenated MUS/STR. MUS embedded in a
  PSID header remains unsupported in libsidplayfp 3.3.0 and in this port.
* `Parse(bytes, fileName)` recognizes a single named file without searching the disk.
  Raw programs need a .prg or .c64 extension, PC64 programs a .p00 to .p99 extension.
  `ParsePrg(bytes)` and `ParseP00(bytes)` explicitly select those formats. Both use
  BASIC startup. A program needs a compatible entry point such as a BASIC SYS line.
* Inspect `FileType`, `InfoStrings`, `Comments`, `DirectoryPath`, `DataFileName` and
  `InfoFileName`. `PlaceInMemory(ram)` writes into a supplied 64 KiB span, sets BASIC
  pointers and installs any supplied 6510 MUS players. SidPlayer does this automatically.

## Look up durations and notes

The following example uses a local HVSC directory and an absolute tune path within it.

```csharp
using SidPlayFp;

string root = Path.GetFullPath(args[0]);
string path = Path.GetFullPath(args[1]);
SidTune tune = SidTune.Load(path);
var lengths = new SidDatabase();
if (!lengths.Open(Path.Combine(root, "DOCUMENTS", "Songlengths.md5")))
    throw new IOException(lengths.Error);
int milliseconds = lengths.LengthMs(tune, tune.StartSong);
var stil = new Stil();
if (!stil.SetBaseDir(root)) throw new IOException(stil.ErrorString);
string? entry = stil.GetAbsEntry(path, tune.StartSong);
string? bug = stil.GetAbsBug(path, tune.StartSong);
string? directoryNotes = stil.GetAbsGlobalComment(path);
```

* `LengthMs` uses `CreateMd5New()` over the complete PSID/RSID file and returns −1 on
  failure. `Length` uses `CreateMd5()` for older Songlengths.txt files and returns
  whole seconds, including the native conversion of a missing duration to zero.
  Both APIs also accept a key and a one-based song number. Other formats have no
  native fingerprint. These MD5 values are catalogue identifiers only.
  `GetSongLength(song)` reads embedded v5 durations independently and returns zero if absent.
* Use `GetEntry`, `GetBug` and `GetGlobalComment` with HVSC-relative paths starting
  with a slash. Select a `StilField` for individual fields. Tune zero asks for the
  complete entry. Missing results return null. Check `Error`, `ErrorString` and
  `HasCriticalError` on the same instance. Catalogue text uses Latin-1 to preserve bytes.
  Keep each mutable catalogue instance on one thread.

## Inspect digital register state

Use the lighter `DigitalSid` for register tracing without analog synthesis.

```csharp
using ReSidFp;

var chip = new DigitalSid(ChipModel.Mos6581);
chip.Write(0x0f, 0x20);
chip.Write(0x12, 0x21);
chip.ClockDigital(100);
byte oscillator = chip.Peek(0x1b);
byte envelope = chip.Read(0x1c);
```

Pass a register offset relative to the SID base address. Advance by the number of cycles
since the last operation. `Peek` leaves the data bus untouched. `Read` drives or discharges it.
`ClockSilent` skips envelopes 1 and 2. `ClockDigital` advances all three.
On `DigitalSid`, filter and volume writes affect only the data bus. A hardware `Reset()` preserves
oscillator phase and clears `StrongPulseSaw`. Create a new instance for power-on state.

One instance belongs to one emulated chip. Independent chips may run concurrently.
They share immutable waveform data. C# 14 field-backed properties update all three voices
when a chip configuration changes. The register loop avoids per-cycle heap allocation.

## License and origin

Anyone can use the library. The managed core is GPL-2.0-or-later.
The separate exSID package uses GPL-2.0-only and the USBSID-Pico package
uses GPL-3.0-or-later. Review the applicable conditions before distributing
software that includes these components.

See [LICENSE](LICENSE), [component notices](NOTICE.md) and the
[upstream source map](upstream.json). This is an independent project. Neither SidMe nor
SidMixMe is required to build or use it.

## Related projects

- [SidMe](https://github.com/mburgst/SidMe) — Listen to the Commodore 64.
- [SidMixMe](https://github.com/mburgst/SidMixMe) — Mix C64 music, voice by voice.
