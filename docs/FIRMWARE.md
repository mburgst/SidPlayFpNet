# USBSID-Pico firmware updates

`SidPlayFpNet.UsbSid` includes an optional UF2 validator and BOOTSEL file copy.
This is a managed extension. The driver's SID and PRG upload commands send
programs to the onboard player. Firmware replacement uses the Pico's mounted
USB storage volume and can start as soon as the first blocks arrive.

**Check the physical board before approving an update.** A BOOTSEL identifier
can be shared by many products with the same processor. It cannot establish
that a device is a USBSID-Pico or identify the PCB revision, wireless variant
or LED wiring. The [USBSID-Pico firmware manual](https://github.com/LouDnl/USBSID-Pico/blob/master/doc/USBSID-Pico-firmware-manual.adoc)
warns that using an RGB build on a board without the corresponding LED can
damage the Pico. Match every hardware detail to the intended release.

## Validate first

Use a trusted local file. The validator never downloads an image, sends a
bootloader command or chooses a drive. Validation can run without a board.
The separate `UsbSidTransport.RequestBootloader` method requires explicit
confirmation. Its three-byte packet follows command 20 and the adjacent
driver commands. It has not been tested on hardware. Rebooting can cause a
disconnect before the host receives a result. Do not retry automatically.

```csharp
using SidPlayFp;

UsbSidFirmware image = UsbSidFirmware.Load(args[0]);
Console.WriteLine($"{image.Target}   0x{image.FamilyId:X8}   {image.PayloadBytes} bytes");
Console.WriteLine(image.Sha256);
```

`UsbSidFirmware.Validate(bytes)` accepts a UF2 in memory. Both forms take a
private snapshot, so subsequent changes to the source cannot alter the image
that will be copied. Compare the displayed SHA-256 with a trusted release
digest when available. Structural checks alone cannot prove authenticity,
bootability or compatibility with a specific USBSID configuration.

## Explicit copy

1. Stop playback and dispose any board connection. Back up settings that
   matter. Put only the intended board into BOOTSEL storage mode using the
   [board manual](https://github.com/LouDnl/USBSID-Pico/blob/master/doc/USBSID-Pico-firmware-manual.adoc).
2. Select the mounted volume root explicitly. Read its `INFO_UF2.TXT` and
   compare the exact Board-ID with the table below. If multiple similar drives
   are present, identify the physical device before proceeding.
3. Show the user the selected root, image, digest and target. Request explicit
   confirmation for that pair. Supply the observed Board-ID independently of
   the image. Keep the device connected throughout the transfer.

```csharp
static void Install(UsbSidFirmware image, string selectedRoot,
    string observedBoardId, bool userApprovedThisUpdate)
{
    image.CopyToBootsel(selectedRoot, observedBoardId,
        confirmFirmwareUpdate: userApprovedThisUpdate);
}
```

| Target | Stock Board-ID | Model line value | Flash range | UF2 family |
|---|---|---|---|---|
| Pico / Pico W | `RPI-RP2` | `Raspberry Pi RP2` | 2 MiB | `0xE48BFF56` |
| Pico 2 / Pico 2 W | `RP2350` | `Raspberry Pi RP2350` | 4 MiB | `0xE48BFF59` Arm secure, `0xE48BFF5A` RISC-V, `0xE48BFF5B` Arm non-secure |

The method accepts a canonical local FAT mount root. On Windows supply a drive
root such as `E:\`. Windows must report a removable drive with the matching
volume label. On Unix the exact path must be a mounted FAT filesystem.
The helper rejects traversal, symbolic links, reparse points, unexpected
bootloader markers and mismatched families. It creates only `USBSID.UF2` at
the root and refuses to overwrite an existing entry. Custom bootloader
identifiers, labels or marker layouts may fail these checks.

The device can disconnect and reboot when it accepts the last block.
A successful return only means the host completed the file copy. Check
the running firmware version after reconnecting. An I/O exception can also
occur after some data reached flash. Check the board state and consult its
recovery instructions before another attempt. The library does not retry.

## Supported UF2 profile

* Each 512-byte block must contain the three [UF2 magic values](https://github.com/microsoft/uf2#file-format),
  a 256-byte payload and the [Raspberry Pi family ID](https://github.com/raspberrypi/pico-sdk/blob/master/src/common/boot_uf2_headers/include/boot/uf2.h).
  Flash payloads share one family and a complete ascending block sequence
  starting at zero. Aligned addresses start at `0x10000000`, increase
  strictly and fit the [stock Pico flash capacity](https://www.raspberrypi.com/documentation/microcontrollers/pico-series.html).
  Sparse pages are allowed. RAM loads, mixed families, data-only images,
  arbitrary absolute writes and container files are rejected.
* Pico 2 images can carry a leading RP2350-E10 workaround. The validator
  accepts the [picotool prefix](https://github.com/raspberrypi/picotool/blob/master/elf2uf2/elf2uf2.cpp)
  at the [default address](https://github.com/raspberrypi/picotool/blob/master/main.cpp)
  `0x10FFFF00`. This is a separate absolute-family block numbered 0 of 2,
  filled with `0xEF`, with or without the RP2 ignore-block tag. It is
  preserved verbatim during copying and excluded from `BlockCount` and
  `PayloadBytes`. The digest covers the entire file.
* Marker checks follow the stock [RP2040 boot ROM](https://github.com/raspberrypi/pico-bootrom-rp2040/blob/master/bootrom/info_uf2.txt)
  and [RP2350 boot ROM](https://github.com/raspberrypi/pico-bootrom-rp2350/blob/master/src/nsboot/usb_virtual_disk.c).
  These checks reduce accidental selection errors. Filesystem metadata can
  be forged and the helper cannot authenticate a board.

The automated checks use synthetic blocks and a temporary directory.
They do not exercise a physical BOOTSEL volume or verify a flash operation.
