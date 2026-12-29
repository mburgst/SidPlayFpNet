# USB hardware in 0.1.0-alpha.8

Install the package for the target hardware. Both packages depend on the
managed player and `SidPlayFpNet.SidUsb`. The latter contains the common USB
contract and Windows backend. Neither is pulled in by software playback.
Projects using a hardware builder from alpha.6 now need the matching package.
The namespace remains `SidPlayFp`.

## Windows

The built-in backend uses the Windows [WinUSB API](https://learn.microsoft.com/en-us/windows-hardware/drivers/usbcon/using-winusb-api-to-communicate-with-a-usb-device).
The target function must be exposed by WinUSB with a registered device interface.
A COM-port-only or D2XX-only binding will not appear. For the Pico's CDC path the
control interface (0) must expose the associated data interface (1). Leave other
USB functions alone. The code does not install drivers, change bindings, flash
firmware or access devices during a build or a normal test run.

The bus looks for live WinUSB device instances, resolves their interface paths
and reads the USB ID, product and serial descriptors. It orders the results by
the Windows physical location path, comparing port numbers numerically. Windows
controller order may differ from libusb bus numbering. Select boards by serial
when the order matters. Opening a session rechecks the descriptors before the
first command. Device ownership is exclusive during playback. Reopen after
unplugging. No automatic replay takes place after a short write.

The managed transports can also run over a host implementation of
`ISidUsbBus` and `ISidUsbConnection`. For example, use
`new UsbSidTransport(bus)` or `ExSidTransport.Open(bus, serial)`.
The built-in bus is Windows-only. No application-specific native DLL, libusb,
libftdi, D2XX, driver installer or MSYS runtime is shipped.

## Playback

Use the builder for one playback session, and dispose the player first.
The two samples below are independent. Hardware produces the audio. Drive it
with `Play` and use player time or a cancellation token as the stopping
condition. Do not wait for PCM frames.

### exSID and exSID+

```csharp
using SidPlayFp;

using var builder = new ExSidBuilder();
using var player = new SidPlayer(SidTune.Load(args[0]),
    options: new PlaybackOptions { Builder = builder, PowerOnDelay = 0 });
while (player.TimeMs < 10_000) player.Play(20_000);
```

* The first available standard board precedes Plus. The FTDI IDs are
  `0403:6001` and `0403:6015`. The USB product must also be exactly
  `exSID USB` or `exSID+ USB`. These IDs alone are shared by other FTDI devices.
* Each SID acquires its own connection. To select a specific board and enable
  synchronous reads, use `new ExSidBuilder(() => ExSidTransport.Open(serial, threaded: false))`.
  Default threaded mode suppresses actual register reads, preserves the SID bus
  value and accounts for elapsed cycles. Both modes support the initial model probe.
* The [libftdi defaults](https://www.intra2net.com/en/developer/libftdi/documentation/ftdi_8c_source.html)
  include a 9,600 baud initialization and 4,096-byte bulk requests. The exSID
  driver then sets 2 Mbaud, 8N1, no flow control and a 1 ms latency setting. Each 64-byte IN packet starts with two status bytes. A version
  handshake supplies `HardwareVersion`. The standard and Plus drivers maintain
  different drift, delay and latch rules and output buffers of 7,936 and 23,808
  bytes respectively. Standard reset includes the 100 µs host wait.
* Like the C++ builder, `ExSidBuilder.Flush()` does not force a packet. The
  lower-level `ExSidTransport.Flush()` explicitly drains the output buffer.

### USBSID-Pico

```csharp
using SidPlayFp;

using var transport = new UsbSidTransport();
using var builder = new UsbSidBuilder(transport);
if (args.Length > 1) builder.Boards(args[1..]);
using var player = new SidPlayer(SidTune.Load(args[0]),
    options: new PlaybackOptions { Builder = builder, PowerOnDelay = 0 });
while (player.TimeMs < 10_000) player.Play(20_000);
builder.Flush();
if (!transport.WaitForIdle(TimeSpan.FromSeconds(1)) || transport.AnyBoardLost)
    throw new IOException("USB transfer did not complete.");
```

* `new UsbSidBuilder()` also works. `ListBoards()` returns serials. Calling
  `Boards` before first use selects one or more boards in the supplied order.
  Without a selection the builder uses the first board. On the lower-level
  transport `Open([])` requests all boards and `Open([""])` the first.
* The player uses `CAFE:4011`, CDC control requests and bulk endpoints 02/82.
  Each board has its own 8,192-byte ring and writer. Each 64-byte timed packet
  carries up to 15 records, each with a register, value and big-endian delay.
  The builder accounts for the register access cycle before enqueueing.
  Register streaming and standalone playback use separate commands below.
* `Flush()` signals the worker. Use `WaitForIdle` when transfer completion
  matters. The native CDC default has no bulk timeout. A positive millisecond
  argument such as `new UsbSidTransport(1000)` limits blocking on faulty hardware.
  On disposal the builder gives pending data up to 500 ms to drain before the
  final reset. A stalled worker is aborted during close. This shutdown safeguard
  is specific to the managed backend.

## Onboard playback and register streaming

The Pico firmware controls which features are available. Query the corresponding
feature bits. The onboard player works independently of the host C64 emulator.
Use its direct transport API while the timed host writer is idle. After any
queued writes call `Flush()` and `WaitForIdle` before switching modes.

```csharp
using SidPlayFp;

using var usb = new UsbSidTransport(timeoutMs: 1000);
if (usb.Open([args[0]]).Count != 1)
    throw new IOException("Selected board unavailable.");
if (!usb.SupportsFeature(0, UsbSidFeatures.Emulator))
    throw new NotSupportedException("The selected firmware lacks the onboard player.");
byte[] data = File.ReadAllBytes(args[1]);
if (data.Length is 0 or > 65535)
    throw new InvalidDataException("This example accepts up to 65535 bytes.");
if (usb.UploadTune(0, data, UsbSidFileType.Sid) != data.Length ||
    usb.PlayerSetPlaytime(0, 60_000) < 0 ||
    usb.PlayerLoad(0, 0) < 0)
    throw new IOException("Board playback failed.");
```

* `UploadTune` sends 64-byte packets carrying 62 data bytes each. The native
  length field wraps to 16 bits. The example rejects oversized inputs.
  Choose `Sid`, `Prg` or `Stdin` for the supplied bytes. Only load programs you trust.
* Board indices and subtunes are zero-based. `PlayerCommand` accepts
  `Start`, `Stop`, `Pause` (toggle), `Next`, `Previous` and `Two`.
  `PlayerMute` uses one-based chips and voices with zero meaning all.
  `PlayerMuted` returns the chip mask and four voice masks.
* `PlayerTime` follows platform C long semantics. Windows and 32-bit
  processes can report negative values after the signed counter wraps.
  `TryGetPlayerTime` returns an unambiguous unsigned millisecond count.
* A tune upload leaves firmware unchanged. See [FIRMWARE.md](FIRMWARE.md)
  for opt-in BOOTSEL copies and the required physical compatibility checks.

The register stream uses vendor interface 7, endpoint 0x87. This is a stream
of SID register snapshots and timing metadata. It carries no PCM audio.
A Windows composite device needs WinUSB on its stream function as well as CDC.
Separate functions are matched to the selected board by product and unique serial.
With an open `usb` connection, the following code captures a short window.

```csharp
if (usb.StreamStart(0, rateHz: 50, sidMask: 1) != 0)
    throw new IOException("Stream unavailable.");
try
{
    await Task.Delay(250);
    if (usb.GetStreamState(0, 0, out var state) && state.Frames != 0)
        Console.WriteLine($"{state.Frames} frames, {state.Cycles} cycles, volume register {usb.ReadCached(0, 0x18)}");
}
finally { usb.StreamStop(0); }
```

Four 64-byte reads are queued before START. Only 63-byte SID frames from
the current session update the cache. Use `StreamQuery` for the 16-byte
information block and `GetSidMemory` for four 32-byte register blocks.
`ReadCached` uses a logical SID to select the board and a board-local
register to select the block. The callback set by `SetStreamCallback`
borrows its frame only for that call. Copy data needed later, avoid blocking
and stop the stream outside the callback. `StreamStartAll` returns the
number of boards started. `StreamStopAll` releases their stream interfaces.

## Verification boundary

The [reproduction guide](UPSTREAM.md) compares device protocol bytes,
cycle fields and transfer sizes with the pinned C and C++ drivers. It also
checks Windows calling conventions with a test-only DLL and temporary file.
These are simulated devices. Wall-clock USB delivery, jitter, real FTDI
driver behaviour, board firmware and analog output still need measurements.

For physical qualification, use the same board, firmware, USB port, clock,
input and explicit power-on delay in both runs. Capture the host's USB trace
and a logic-analyzer trace of SID PHI2, chip select, R/W, address and data.
Compare the ordered control and bulk payloads, then count PHI2 edges between
register strobes. Record startup/reset time, jitter, maximum deviation and
underruns separately. FTDI packet boundaries and modem status belong to the
USB capture. The programmed SID cycle count alone cannot establish bus latency.
