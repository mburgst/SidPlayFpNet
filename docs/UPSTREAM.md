# Updating the port

The exact native sources and their C# counterparts are recorded in [upstream.json](../upstream.json).
A mapping identifies code to review. It does not claim that every feature in a file is complete.

Run `./tools/Test-UpstreamMap.ps1 -LibSidPlayFp $sp -LibReSidFp $re` using
local Git checkouts. The alpha.9 inventory covers 145 paths in libsidplayfp
and 52 paths in libresidfp under their pinned `src/` trees. It checks both
sides of each mapping and excludes seven documentation and license files.
The two USB submodule entries are counted as integration points. Compiler
macros, byte order helpers, arrays and catalogue MD5 are handled by .NET
language or library features. The original guest images remain external.

## Managed checks

Run `dotnet run --project tests/Checks -c Release`. The console runner checks behaviour and
compares deterministic results to fingerprints taken from a native build. No downloads,
native code, music collection or firmware are required for these checks.

The alpha.4 through alpha.6 comparisons used Windows x64, .NET 10 and GCC 16.2.0 in UCRT64.
One reference compiled the original libresidfp 1.3.1 C++ sources with the scalar resampler.
The other linked the existing SidMe static archive built with runtime SIMD dispatch.
The SidMe build script initializes the SIMD inner-product accumulator to zero, matching
the upstream scalar code. The C# SIMD and scalar paths also start at zero.

| Probe | Values checked |
| --- | ---: |
| All four base rows and five combined rows per model and strength | 139,264 |
| Digital reads and peeks under deterministic register traffic | 97,626 |
| Synthetic PSID and RSID files, parsed fields or rejection | 736 |
| Filter table entries, native comparison only | 10,618,882 |
| Exact DAC doubles, 8/11/12 bits, both models and three leakage levels | 38,400 |
| Limiter inputs from −81920 through 81920 inclusive | 163,841 |
| Mono PCM samples across 60,834,454 chip cycles | 3,236,590 |
| MOS6510 opcode traces across all 256 instruction bytes | 2,048 |
| ADC, SBC and ARR accumulator and status pairs | 786,432 |
| CIA register and interrupt traces across three models | 20 |
| VIC-II register values across five models, plus IRQ and BA transitions | 38,400 |
| Synthetic file playback, mono chip buffers plus mixed PCM values | 535,490 |
| SIDLite PCM samples across 10,735,174 clocks | 322,386 |
| SIDLite register reads, plus one level measurement for each of 11,063 blocks | 354,016 |
| OPL records, including mono, stereo, status and register tests | 79,683 |
| Additional SIDLite and FM file playback, raw and mixed PCM values | 443,857 |
| MUS and MUS/STR playback with both SID engines, raw and mixed PCM values | 395,496 |
| BASIC-started PRG and P00 with both SID engines and local firmware, raw and mixed PCM values | 324,595 |
| File loader cases including path handling, metadata, fingerprints, payload and 64 KiB memory | 293 |
| Tune loader lifecycle commands | 111 |
| Relocated o65 objects, including data and exports | 258 |
| Memory and ROM bytes across eight banking configurations | 458,784 |
| Additional FM converter and Y8950 reset trace bytes | 121,278 |
| Songlengths results in the synthetic catalogue suite | 72 |
| STIL and BUGlist queries in the synthetic catalogue suite | 621 |
| Stateful player and builder commands | 405 |
| PCM values in those sequences | 377,205 |
| MOS6510 debug output in the player test, bytes | 195,824 |
| SidInfo results with ten optional local ROMs | 33 |
| exSID and USBSID recording transport events | 116 |

All comparisons use exact equality. The PCM checks include the produced sample counts,
consumed cycles, data bus, OSC3 and ENV3. The 84 configurations cover both chips,
all three sampling modes, 8/32/44.1/48/96/192 kHz and two nominal clock rates. At
44.1 and 48 kHz they also include the single-precision PAL-B, NTSC-M, PAL-N and PAL-M
clock values passed by libsidplayfp. Register probes vary filter routing, cutoff, resonance,
capacitors, leakage, noise, external input and reset. The tests include live changes of model
and sample rate and compare both clock overloads. They contain no music.

The original digital and header fingerprints cover LF-terminated responses. The audio
fingerprint covers little-endian binary DAC, limiter and PCM results with block metadata.
In native mode the runner also compares each result directly and reports the first differing
samples. Equality on this corpus does not guarantee every possible register stream or platform.
Snapshots use managed objects and preserve noise and ring-buffer history. The tests verify
sample-exact continuation after restoring on the same and on another managed instance.

The managed parser explicitly rejects data offsets inside a header and requires two actual
payload bytes for the duplicate-load-address hint. Malformed files are tested on the managed
side. The standard native suite only receives controlled synthetic inputs.

## Native states

The alpha.9 comparison uses .NET 10 on Windows x64 and the pinned C++ sources.
Rebuild `tools/reference.cpp` before using `--reference`. Command K checks
both chip models and all three sampling methods. Across six cases it compares
69,232 state bytes and 8,998 subsequent PCM values. C++ and C# each consume
the other implementation's state. Only padding and unused resampling fields
are zeroed for the comparison. The supported native layout is little-endian
x64 with a 616-byte header, plus two 16,384-byte histories for sinc sampling.
Explicitly configure both filter curves, 6581 range and capacitors, clock
and sampling parameters before saving in C++ to initialize its parameter fields.

The native layout retains the receiving noise generator and narrows cutoff
to eight bits. Native continuation is compared after the same restore on
both sides. Managed snapshots preserve these fields. The standalone emu8950
snapshot also uses managed state. Its raw C struct contains process pointers
and is unsuitable for exchange as a file.

## USBSID-Pico extensions in alpha.8

The stream test builds the same driver with the optional
`USBSID_SID_STREAM` flag. With `us` set to the driver root, run

```sh
g++ -std=c++17 -O2 -pthread -DUSBSID_SID_STREAM -Itools/usbsid-test -I"$us/src" \
    tools/usbsid-extended-reference.cpp -o artifacts/usbsid-extended-reference.exe
dotnet run -c Release --no-build --project tests/Checks -- --usbsid-extended artifacts/usbsid-extended-reference.exe
```

The 2,526-record comparison includes 10 completed uploads with 132,021
synthetic bytes in 2,165 packets, four interrupted uploads, board commands,
time and mute replies, stream callbacks, caches and session changes.
The comparison checks the original platform-specific C long result before
normalizing a known time value for the portable fingerprint.

The UF2 helper is an independent extension. The original C++ driver contains
the onboard tune uploader and bootloader command number, without a UF2 writer.
The `--usb` suite validates generated UF2 blocks and simulated BOOTSEL volumes.
No tests reboot a device, write to a physical board or download firmware.

## USB drivers in alpha.7

The two hardware gitlinks of libsidplayfp 3.3.0 are pinned separately in
`upstream.json`. Run the following in a UCRT64 shell with `sp` pointing to
that source tree and both submodules checked out. These local programs use
test doubles in place of FTDI, libusb and WinUSB. They load no firmware.

```sh
ex="$sp/src/builders/exsid-builder/driver"
us="$sp/src/builders/usbsid-builder/driver"
mkdir -p artifacts
gcc -std=gnu11 -O2 -static -pthread -I"$ex" tools/exsid-usb-reference.c \
    tools/exsid-usb-reference.threaded.c -o artifacts/exsid-usb-reference.exe
g++ -std=c++17 -O2 -static -pthread -Itools/usbsid-test -I"$us/src" \
    tools/usbsid-usb-reference.cpp -o artifacts/usbsid-usb-reference.exe
gcc -std=c11 -O2 -Wall -shared tools/winusb-test.c -o artifacts/winusb-test.dll
dotnet build SidPlayFpNet.slnx -m:1 -c Release
dotnet run -c Release --no-build --project tests/Checks -- --exsid-usb artifacts/exsid-usb-reference.exe
dotnet run -c Release --no-build --project tests/Checks -- --usbsid-usb artifacts/usbsid-usb-reference.exe
dotnet run -c Release --no-build --project tests/Checks -- --winusb-test artifacts/winusb-test.dll
```

* The exSID probe compiles exSID.c twice, with and without EXSID_THREADED.
  Both models together produce 205 FTDI buffers and 553,088 payload bytes.
  The managed tests reconstruct those buffers from 306 bulk OUT requests and
  compare every byte and buffer boundary. The reference stub records calls
  above the FTDI layer. Control setup, status-byte removal and USB request
  sizes are checked separately against the libftdi conventions in [USB.md](USB.md).
* The USBSID probe includes USBSID.cpp and USBSID_Manager.cpp. Its fake libusb
  records 461 events including 164 timed packets with 2,358 attempted writes,
  controls, responses and three injected failures. Coverage includes three
  boards, six logical slots, firmware fallback and ring wraparound.
* The Windows-only fixture tests the P/Invoke bindings using WinUSB-compatible
  exports with an ordinary temporary disk file. It checks interface selection,
  descriptor decoding, short transfers, timeouts, cancellation and reopening.
  It does not exercise hardware discovery on an actual Windows USB stack.
* `--usb` runs the offline subset. A normal test run includes it. See the
  [hardware guide](USB.md) for the limits of these comparisons.

For upgrades compare the two upstream gitlinks and their contents. For example,
run `./tools/Compare-Upstream.ps1 -Library exsid-driver -Repository $ex -Target HEAD`
and repeat with `-Library usbsid-driver -Repository $us`.

## Player and builders

Each controls script maintains a single native and a single managed machine.
The binary response includes both software builders' names and credits, live
device counts, selected SID models, effective power-on delay, speed, driver
location, error state and elapsed time. Each play block adds buffer estimates,
timer, registers, unmixed chip and FM buffers and mixed samples. The debug test
also compares complete LF-delimited MOS6510 output on a separate pipe.

The scripts exercise four mute bits, filter routing, ten reSIDfp controls before
and after loading, model overrides, fallback addresses, resetting, repeated
configuration, disabling SIDs, switching builders, changing subtunes, the zero-X/Y
patch and live mono/stereo changes. They include CPU halt and missing tune errors.
Alpha.9 adds FM-only playback and direct edits to the raw chip buffers before
mixing. The combined SHA-256 is
`6E6C9DA97B57DDC304D3F6FEBF6F6A8052F5AB876E332255BBDB84F8AB35D336`.
An additional local CPU sweep compared 1,843,612 bytes of debug output for
2,048 opcode and interrupt cases. It is separate from the player fingerprint.

### Behavior to preserve during updates

* The 3.3.0 implementation sets a mute bit for true despite the inverted
  description in sidplayfp.h. It records the raw write before applying masks.
* `reset` preserves locked devices. A tune load or changed chip configuration
  releases them and creates new ones. The old CPU frequency and OPL access
  clock affect the first FM samples after a change. The two endpoint timestamps
  for elapsed time are each truncated to milliseconds before subtraction.
* `Info` identifies firmware by the original ROM table. The optional ROM test
  accepts files named kernal-*.bin, basic-*.bin and chargen-*.bin. Unknown ROMs
  remain unknown. The offline checks do not need any firmware.
* The hardware comparison compiles the original builders and emulators with
  recording transports. It covers register and delay splitting, bus reads,
  physical SID selection, single and multi-board routing, pacing and release.
  Additional managed tests cover device exhaustion, transport failures,
  ring-buffer stalls, resynchronization and CPU-driven writes through SidPlayer.
  These tests make no claims about physical timing, USB drivers or audio output.

Use the configured upstream source trees including the hardware submodule
headers. As in the player comparison below, `lite` denotes the SIDLite builder
directory. Only the optional reference executables require a C++ compiler.

```sh
lite="$sp/src/builders/sidlite-builder"
g++ -std=c++17 -O3 -static -I"$re/src" -I"$sp/src" tools/controls-reference.cpp \
    "$sp/src/.libs/libsidplayfp.a" "$lite/.libs/libsidplayfp-sidlite.a" \
    "$sp/src/.libs/libsidplayfp.a" "$re/src/.libs/libresidfp.a" -o artifacts/controls-reference.exe
g++ -std=c++17 -O2 -static -I"$sp/src" tools/info-reference.cpp \
    "$sp/src/.libs/libsidplayfp.a" "$lite/.libs/libsidplayfp-sidlite.a" \
    "$sp/src/.libs/libsidplayfp.a" -o artifacts/info-reference.exe
g++ -std=c++17 -O2 -static -DHAVE_CONFIG_H -I"$sp/src" tools/hardware-reference.cpp \
    "$sp/src/sidemu.cpp" "$sp/src/EventScheduler.cpp" "$sp/src/sidplayfp/sidbuilder.cpp" \
    -o artifacts/hardware-reference.exe
dotnet run -c Release --project tests/Checks -- --controls artifacts/controls-reference.exe
dotnet run -c Release --project tests/Checks -- --info artifacts/info-reference.exe "$romdir"
dotnet run -c Release --project tests/Checks -- --hardware-reference artifacts/hardware-reference.exe
```

## Formats and catalogues in alpha.5

The additional comparisons used the same Windows x64 toolchain and libsidplayfp
3.3.0. The file suite writes temporary synthetic files and loads them by name.
It checks acceptance, path components, addresses, timing, chip data, comment and
information strings, both HVSC fingerprints, the entire payload and every byte
of prefilled C64 RAM after placing the program. Cases include all 256 PETSCII
values, separate parts opened in either order, concatenated MUS/STR, fallback
to mono, PC64 numbering, SID header precedence, NTSC and v5 trailers. Truncated
PC64 headers are rejected before reading the title. Out-of-range loads are
rejected before writing to RAM. Unsafe native reads are excluded from the oracle.

The original MUS guest programs are not distributed. To use local programs
you have permission to use, run `./tools/Import-Mus.ps1 -Source ../libsidplayfp`
from PowerShell with a built source tree. Add `-Assembler /path/to/xa` to
assemble the source files in that tree. The tool writes two binary images
under the ignored `artifacts/mus` directory. Load that directory with
`MusPlayerImages.Load` and attach the result with `SidTune.WithMusPlayers`.
The default test run checks the file formats, metadata and synthetic RAM
patching without these programs. For guest playback, native catalogue checks
and full RAM comparisons set the environment variable `SIDPLAYFPNET_MUS`
to the absolute directory containing the two images. The native format test
verifies both full and guest-free digests. Check the source notices and
byte offsets in `SidTune.Mus.cs` when updating local guest programs.

The four MUS playback cases produced 134,631 frames. The optional PRG and P00
probes start a BASIC SYS program and check that its register writes occurred.
Using local KERNAL 901227-03, BASIC 901226-01 and character ROM 901225-01
produced 130,947 frames. Both comparisons include CIA1 timer values, SID status,
separate chip audio and mixed samples. Firmware stays outside the project.

The catalogue checks cover both fingerprints, fractional seconds, missing and
malformed records, STIL version changes, three line endings, subtune and field
selection, directory comments, BUGlist and error states. The native reference
compares returned text and public status. Debug logging uses managed diagnostics.
Independent local checks also compared 88,856 durations in 61,722 records,
both identifiers for 192 SID files and 169,592 STIL v86 / BUGlist queries.
The source archive includes only synthetic inputs.

Build the optional format and catalogue tools against the same configured
checkout as the player reference. Use static linking in UCRT64 so a different
runtime DLL cannot change the comparison or prevent the helper from starting.

```sh
g++ -std=c++17 -O2 -static -I"$sp/src" tools/format-reference.cpp \
    "$sp/src/.libs/libsidplayfp.a" -o artifacts/format-reference.exe
g++ -std=c++17 -O2 -static -DHAVE_CXX17 -I"$sp/src" tools/database-reference.cpp \
    "$sp/src/.libs/libsidplayfp.a" -o artifacts/database-reference.exe
g++ -std=c++17 -O2 -static -I"$sp/src" tools/stil-reference.cpp \
    "$sp/src/.libs/libstilview.a" -o artifacts/stil-reference.exe
dotnet run -c Release --project tests/Checks -- --catalog artifacts/format-reference.exe \
    artifacts/database-reference.exe artifacts/stil-reference.exe
dotnet run -c Release --project tests/Checks -- --mus artifacts/reference.exe
dotnet run -c Release --project tests/Checks -- --programs artifacts/reference.exe \
    "$kernal" "$basic" "$chargen"
```

For an optional local sweep, supply a trusted HVSC root. This checks every duration
in Songlengths.md5, both keys and selected subtunes for up to 128 PSIDs and 64
RSIDs, plus STIL and BUGlist queries for every listed path. The local native
processes receive the catalogue paths and selected file bytes. No network
access, audio rendering or copying of the collection is involved.

```sh
dotnet run -c Release --project tests/Checks -- --hvsc artifacts/database-reference.exe \
    artifacts/stil-reference.exe "$hvsc"
```

## Local HVSC audio comparisons

The optional `--hvsc-audio` command streams a trusted local PSID/RSID collection
through the managed player and a separate C++ test process. Compare each engine
with its own upstream builder. The two builders produce different audio by design.
No player package depends on the probe. Do not distribute local ROMs, tunes,
test plans or journals with the source or packages.

Build the pinned static libraries as for the player tests below. Set `sp` and
`re` to those source directories. On Windows add `-static` to the link command.
The protocol requires a little-endian host.

```sh
mkdir -p artifacts
lite="$sp/src/builders/sidlite-builder"
g++ -std=c++17 -O3 -Wall -Wextra -I"$re/src" -I"$sp/src" tools/hvsc-reference.cpp \
    "$sp/src/.libs/libsidplayfp.a" "$lite/.libs/libsidplayfp-sidlite.a" \
    "$sp/src/.libs/libsidplayfp.a" "$re/src/.libs/libresidfp.a" -o artifacts/hvsc-reference.exe
dotnet build tests/Checks -c Release
test=tests/Checks/bin/Release/net10.0/Checks.dll
probe=artifacts/hvsc-reference.exe
dotnet "$test" --hvsc-audio-checks "$probe"
```

The self-test uses generated programs and deliberately exercises failed loads.
For a private run, point `hvsc` at the collection root. Supply KERNAL, BASIC and
character ROM paths in this order for all runs that require firmware, including
BASIC programs. Omit the entire `--roms` option for the built-in environment.

```sh
# Short startup test of each .sid file's default song.
dotnet "$test" --hvsc-audio "$probe" "$hvsc" artifacts/startup \
    --roms "$kernal" "$basic" "$chargen" --blocks 10 --workers 4

# Three minutes of each of 20 files, spread deterministically over the collection.
dotnet "$test" --hvsc-audio "$probe" "$hvsc" artifacts/long \
    --roms "$kernal" "$basic" "$chargen" --seconds 180 --limit 20 --timeout 1800

# Every subtune to its own catalogue duration. This can take days.
dotnet "$test" --hvsc-audio "$probe" "$hvsc" artifacts/catalogue-audio \
    --roms "$kernal" "$basic" "$chargen" --all-songs --songlengths --workers 4 --timeout 7200
```

* Both engines run by default. Use `--engine fp` or `--engine lite` to isolate one.
  Each comparison starts a new player and builder with delay zero, 48 kHz stereo
  and identical input bytes. Only the helper process and lookup tables persist.
  The event budget defaults to 8000 per call (`--budget` accepts 1 through 12000).
  Keep call boundaries identical because SIDLite updates depend on them.
* Select one length mode. `--blocks` fixes the call count. `--seconds` defaults to
  one second. `--songlengths` looks up the complete file fingerprint and the
  selected song in `DOCUMENTS/Songlengths.md5`. Missing or zero lengths fail.
  Timed tests finish the first complete block reaching the requested number of
  frames. Use the actual frame count divided by 48000 for measured duration.
* `--offset` and `--limit` select files in SHA-256 order of UTF-8 relative paths
  with forward slashes. `--all-songs` expands each selected file. Alternatively,
  pass a UTF-8 `--plan list.tsv` containing one relative path per line and an
  optional tab followed by a one-based song number. Omitted or zero means the
  start song. Blank lines and lines beginning with # are ignored. Duplicate
  requests are removed before slicing a plan in input order.
* Every block checks frame count, CIA1 timer A, 32 registers per SID, each raw
  SID stream, any FM stream and both stereo channels. Samples are compared as
  exact 16-bit integers. A mismatch records the first differing value or field.
  `values` counts all checked sample values in matched cases, including the mix.
  `silent` counts matches with a zero peak in the mix. Startup tests can cover
  only the loader or silence. They cannot establish agreement later in a song.
* `--workers` defaults to 2. `--timeout` sets a native watchdog per engine and
  song in seconds (default 300). Create an empty `stop` file in the report
  directory or press Ctrl+C to stop between comparisons. Remove the file before
  resuming. Keep the report directory private. It contains `settings.json` and
  an append-only `cases.jsonl` with relative paths, hashes and measurements.
  No audio or tune data is saved. The latest record for each path, song request
  and engine is authoritative. Only exact successes with the same input hash
  are reused. Build, ROM, database or render-setting changes require a fresh
  directory. An interrupted final record can be retried.
* Exit 0 means every requested comparison passed, 1 indicates at least one
  divergence, rejection, halt, timeout or error, and 2 signals an incomplete
  run or configuration issue. For independent reproduction, select the failed
  case in a one-line plan and use a new directory and one worker.

## SIDLite and FM comparisons

The SIDLite probe covers both SID models, PAL and NTSC clocks, RealSID mode on
and off, all 2048 filter cutoffs and eight rates from 8 to 48 kHz. The native
builder first converts the system clock to a float, then the SIDLite API truncates
it to an integer. The output count uses a four-bit fractional clock. Envelope
updates stop at the current call boundary, even part way through a seven-cycle
step. Four native waveform latches have no initializers (ring and sync sources,
OSC3 and ENV3). The managed chip initializes them to zero and the native direct
probe uses static storage for the same starting point. Later resets retain them.
The player comparison uses the unmodified C++ builder.

The FM probe covers YM3526, YM3812 and the Y8950 core in the pinned
`src/libs/emu8950` tree. It checks 48,908 mono and 27,522 stereo frames plus
3,253 other observations. It exercises algorithms, envelopes, rhythm, register
readback, timer status, CSM, panning, masks, rate conversion, ADPCM and snapshot
restoration. The player uses the 3,579,545 Hz Sound Expander clock. Its mono FM
input is centered in the simple mixer. The standalone chip can also produce stereo.

The FM adapter intentionally follows the call order of 3.3.0. On a cold start
the OPL ratio is set using PAL-B before the tune model is applied. On each access
the native adapter adds its previous rounding error, rounds upward and stores
the rounded value minus the unrounded value. OPL can consequently produce more
samples than the SID, even on a zero-cycle access. The mixer consumes the SID
frame count. The managed buffer grows as needed. The reference has a fixed
20 ms buffer, so keep native FM comparison budgets small and use trusted inputs.

The 16 expansion cases add SIDLite PSID and RSID programs, both C64 FM models
with both SID engines, automatic and forced expansion, mirrored I/O, mono and
stereo, and separate OPL sample comparisons. Their 118,081 frames have the
combined response SHA-256
`CD6824F8F9AF5540CF167703F8D082F1ACCBA2A948D8F9B2BFFB9AC8981B972F`.

To refresh the managed SIDLite data after a source update, run
`./tools/Import-SidLiteTables.ps1 -Source ../libsidplayfp`. Inspect the resulting
arrays and upstream preprocessor branches before updating any reference values.
The OPL tables use the generating equations and integer sequences in emu8950.c.
Review the vendored version, the license and any local source changes together.

## Playback comparisons

The player probe creates 16 complete files containing small 6510 hardware tests.
The corpus covers PSID 1–5, RSID 2–5, five C64 models, both SIDs, all three CIAs,
VBI and CIA timing, sprite DMA, bank switching, light pen, NMI, custom driver
placement, fixed startup delays, subtunes, both sampling methods and up to four SIDs.
For each block it compares the frame count, CIA1 timer value, every chip's 32 status
bytes and unmixed samples, and every mono or interleaved stereo sample. It uses
libsidplayfp's public API with ReSIDfpBuilder and SimpleMixer as the reference.
The 156,869 output frames including their raw chip data and block metadata yield
SHA-256 `CB0127C0786594C3F9CC889296DB03F4549209F66E15D8C6E879C3E52C3E80AE`.
On a mismatch check the reported file, block, device, field and byte offset.

Use the same clock, chip models, firmware, sample rate, subtune, delay and sequence
of scheduler budgets on both sides. A delay above 8191 selects a random startup in
libsidplayfp and is rejected by the managed API. The comparison uses a fresh player
per file. The file suite exercises the same end-to-end path as `SidPlayer.Play`.
Separate tests verify that arbitrary `Read` chunks reconstruct identical PCM.

For private cross-checks, use trusted local files. The following commands compare
200 blocks of 8,000 scheduler events per file at 48 kHz stereo. They use
the default subtune and keep the compared data in memory. Long comparisons require
more memory. The runner writes no audio or music files.

The local alpha.4 acceptance run covered 33 distinct files with SIDLite.
Nine of them requested FM and were also checked with reSIDfp. Two BASIC RSIDs
used local firmware. Two FM files, including the two-SID file previously
unsupported in alpha.3, ran beyond the catalogued durations of their starting
songs with each engine (12.66–12.68 and 62.59–62.67 seconds rendered). Other
files were sampled in shorter windows. Across these runs all 13,492,863 stereo
frames and 52,985,102 PCM values (raw chips, FM and mixed samples) agreed with
the corresponding C++ engine. The different SID engines can yield different
frame counts for the same scheduler budget.

The earlier alpha.3 acceptance run covered 25 distinct files, including two BASIC
RSIDs with firmware and two- and three-chip programs. Repeated runs with firmware
or longer durations are included in the 12,567,132 stereo frames and 40,132,571
PCM values (chip and mixed buffers). All compared values matched. Four runs extended
beyond the catalogued playing time, with the longest reaching 91.29 seconds.
The other runs used shorter windows. One additional file required FM OPL and was
rejected before playback. Private files and firmware are excluded from the project.

```sh
dotnet run -c Release --project tests/Checks -- --library artifacts/reference.exe 200 a.sid b.sid
dotnet run -c Release --project tests/Checks -- --rom-library artifacts/reference.exe 200 kernal.bin basic.bin chargen.bin a.sid
dotnet run -c Release --project tests/Checks -- --lite-library artifacts/reference.exe 200 a.sid b.sid
dotnet run -c Release --project tests/Checks -- --lite-rom-library artifacts/reference.exe 200 kernal.bin basic.bin chargen.bin a.sid
```

## Regenerating the 6510 driver

The normal .NET build includes managed byte spans for the original o65 guest
program and compressed power-on data. Only a maintainer updating these resources
needs the upstream build. In the pinned libsidplayfp tree regenerate
`src/psiddrv.bin` from `src/psiddrv.a65` using the xa and od commands at the top
of that file. From the managed project run the following PowerShell command.

```powershell
./tools/Import-Driver.ps1 -Source ../libsidplayfp
```

Review the changed assembler and both data spans. The managed relocator loads
the embedded 16-bit o65 text segment into a single page and refuses unsupported
relocation records. Review it if the driver layout changes. Run all native comparisons
before accepting the new image.

## Compare a prospective release

Use PowerShell 7, Git with `--no-lazy-fetch`, and existing full local checkouts with the
relevant tags. For example, a comparison with the previous releases can be run with

```powershell
./tools/Compare-Upstream.ps1 -Library libresidfp -Repository ../libresidfp -Target v1.3.0
./tools/Compare-Upstream.ps1 -Library libsidplayfp -Repository ../libsidplayfp -Target v3.2.0
```

For an upgrade, substitute the candidate tags. The report checks the pinned tag against
its commit ID, lists changed paths and highlights C# files needing review. Examine every
unmapped entry, including additions, deletes and submodule updates. The script does not
fetch, change a checkout, edit source files or apply patches.

## Recheck against native code

For maintainers only. Build the two upstream libraries from the pinned sources with static
archives enabled. In a shell with a compatible C++17 compiler and both built source
trees, the following commands build the isolated comparison program. Adjust paths to match
your build. On Unix omit the executable suffix and adapt any platform linker flags.

```sh
re=../libresidfp
sp=../libsidplayfp
lite="$sp/src/builders/sidlite-builder"
mkdir -p artifacts
g++ -std=c++17 -O3 -Wall -Wextra -I"$re/src" -I"$sp/src" tools/reference.cpp \
    "$sp/src/.libs/libsidplayfp.a" "$lite/.libs/libsidplayfp-sidlite.a" \
    "$sp/src/.libs/libsidplayfp.a" "$re/src/.libs/libresidfp.a" -o artifacts/reference.exe
dotnet run -c Release --project tests/Checks -- --reference artifacts/reference.exe
g++ -std=c++17 -O2 -I"$lite/sidlite" tools/sidlite-reference.cpp \
    "$lite/sidlite/.libs/libsidlite.a" -o artifacts/sidlite-reference.exe
g++ -std=c++17 -O2 -I"$sp/src" tools/opl-reference.cpp \
    "$sp/src/.libs/libsidplayfp.a" -o artifacts/opl-reference.exe
dotnet run -c Release --project tests/Checks -- --synthesis artifacts/sidlite-reference.exe artifacts/opl-reference.exe
```

For the second, scalar comparison use the original sources from the pinned checkout
with its configured headers. These commands assume Bash and an in-tree upstream build.

```sh
g++ -std=c++17 -O3 -I"$re/src" -I"$sp/src" tools/reference.cpp \
    "$sp/src/.libs/libsidplayfp.a" "$lite/.libs/libsidplayfp-sidlite.a" \
    "$sp/src/.libs/libsidplayfp.a" "$re"/src/*.cpp "$re"/src/resample/SincResampler.cpp \
    "$re"/src/residfp/residfp.cpp -o artifacts/scalar.exe
DOTNET_EnableHWIntrinsic=0 dotnet run -c Release --project tests/Checks -- --reference artifacts/scalar.exe
```

The Windows builds also used `-static`. The native program is a test instrument.
Keep it out of the managed packages. The release checks also work with the normal
.NET hardware intrinsics setting and either reference build.

To recheck the independent device traces, use the same configured source tree.
The CPU and CIA tools are invoked by the runner. Compare the five VIC-II hash lines
with the constants in `tests/Checks/VicChecks.cs`. On Windows use `-static` for
these tools too. Mixing MinGW runtime DLLs can introduce CRLF into binary output.

```sh
g++ -std=c++17 -O2 -DHAVE_CONFIG_H -I"$sp/src" tools/cpu-reference.cpp \
    "$sp/src/.libs/libsidplayfp.a" -o artifacts/cpu-reference.exe
g++ -std=c++17 -O2 -DHAVE_CXX17 -I"$sp/src" tools/cia-reference.cpp \
    "$sp/src/.libs/libsidplayfp.a" -o artifacts/cia-reference.exe
g++ -std=c++17 -O2 -DHAVE_CXX17 -I"$sp/src" tools/vic-reference.cpp \
    "$sp/src/EventScheduler.cpp" "$sp/src/c64/VIC_II/mos656x.cpp" -o artifacts/vic-reference.exe
dotnet run -c Release --project tests/Checks -- --devices artifacts/cpu-reference.exe artifacts/cia-reference.exe
artifacts/vic-reference.exe
```

1. Reproduce the baseline and check both candidate versions together.
2. Review native changes, update the corresponding C# code and add focused tests.
3. Investigate every difference before changing a fingerprint. The native comparison
   prints the reference digest and checks the full response before it checks the pin.
4. Update version tags, commit IDs, mappings, release notes and reviewed fingerprints
   together. Run the independent .NET checks and test the packages in clean consumers.
