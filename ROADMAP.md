# Full port roadmap

The goal is complete coverage of the two pinned libraries, including features outside
the current SidMe and SidMixMe builds. Each milestone needs behavioural tests against
the corresponding upstream version. A working player alone does not establish parity.

| Area | State | Next acceptance test |
| --- | --- | --- |
| Digital SID | Implemented | Retain register and waveform comparisons during C64 integration |
| PSID / RSID | Parsing, execution and identification | Keep format, relocation, bank boundary and both HVSC fingerprint checks |
| Analog SID | Implemented | Extend exact Windows x64 DAC, filter, limiter and PCM checks to additional runtimes and architectures |
| Audio clocking | Implemented, including binary state exchange with libresidfp 1.3.1 on little-endian x64 | Recheck both clock overloads, all three sampling methods, managed snapshots and native layouts when changing ABI or version |
| C64 | Implemented for SID playback | Keep half-cycle and bus tests for all five machine models, three CIA revisions and all 256 opcode bytes. Extend to longer independent traces and more firmware versions |
| Tune execution | PSID, RSID, MUS/STR, PRG and PC64 programs, reset and reload | Expand firmware and repeat-load coverage. Recheck MUS players on each upstream update |
| Formats and catalogues | MUS/STR, PRG/C64, P00–P99, Songlengths, STIL and BUGlist implemented | Recheck the file loader, guest RAM, legacy and whole-file fingerprints, durations and field lookups on subsequent HVSC editions |
| Engines and mixer | reSIDfp, SIDLite, FM OPL, mixer, live controls and extra chip addresses | Preserve exact PCM across runtime settings, masks, song changes and mixer switches |
| Builders | Device locking, sharing, configuration, direct register handles and custom backends | Recheck construction order, ownership, reset and release on each upstream update |
| Hardware support | Managed exSID / exSID+, USBSID-Pico CDC, register streams, uploads, board player, opt-in UF2 copy, WinUSB and injectable buses | Verify physical descriptors, PHI2 timing, jitter and stream sessions on real boards. Validate firmware updates on matching hardware |
| Player API | Configuration, lifecycle, time, status, buffers, CPU debug, SidInfo and ROM detection | Extend diagnostics and failure tests with each upstream release. Keep testing the packages in separate .NET consumers |
| Overall parity | Reviewed against 3.3.0 and 1.3.1 in alpha.9 | Repeat the [source inventory and native comparisons](docs/UPSTREAM.md) with each update. Broaden long-running input coverage, hardware qualification and architecture testing before declaring a stable release |

## Integration goals

* SidMixMe can use the public SidWrite callback recording cycle, chip, offset and value.
  Compare application-level traces before switching engines.
* SidMe needs continuous playback, subsong selection, ROM handling, live and cached playback
  with identical startup parameters and reproducible comparisons between chip settings.
  Keep mutable state per chip, including 6581 filter settings.
* Keep audio device access, export codecs, the player UI and application caches separate.
  Replacing these two SID libraries alone does not replace miniaudio or LAME.
* Retain the current native applications as references until compatibility, audio quality,
  steady-state allocation and rendering speed have been verified on each target platform.
