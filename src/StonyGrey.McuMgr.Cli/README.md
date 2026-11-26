# smith

MCUmgr commands and firmware update for Zephyr devices, from a terminal. The tool is built on [StonyGrey.McuMgr](https://www.nuget.org/packages/StonyGrey.McuMgr).

```bash
smith os info --serial COM5 --rtscts
smith image list --udp 192.0.2.1
smith update zephyr.signed.bin --serial /dev/ttyACM0
smith fs download /lfs1/app.log app.log --serial /dev/ttyACM0
smith shell run kernel uptime --serial /dev/ttyACM0
```

Every command names the device with `--serial`, `--udp`, or `--bluetooth`. `smith --help` lists the commands, and each group and command has its own `--help`.

| Group | Commands |
|---|---|
| `os` | `echo`, `info`, `tasks`, `memory`, `time`, `set-time`, `reset` |
| `image` | `list`, `test`, `confirm`, `erase`, `slots` |
| `stat` | `list`, `read` |
| `settings` | `read`, `write`, `delete`, `save`, `load` |
| `fs` | `download`, `upload`, `length`, `hash` |
| `shell` | `run` |
| `device` | `groups`, `erase-storage` |
| | `update`, `scan` |

`update` uploads the image, marks it for one trial start, resets the device, and confirms the image after the device has answered while running it. A device with several images takes one file for each: `--image 1=net_core.signed.bin`.

A command that fails prints the reason on one line and exits with 1.

## Building

`smith` is not a NuGet package. `lib/publish-smith` builds a program that needs no .NET installed and has all three transports. With no argument it builds for the system it runs on:

- `lib/publish-smith macos` writes `artifacts/smith-macos/smith.app`, for Apple silicon. The program is `smith.app/Contents/MacOS/smith`.
- `lib/publish-smith windows` writes `artifacts/smith-windows/smith.exe`, for x64.

On Linux, `dotnet run --project src/StonyGrey.McuMgr.Cli -f net11.0 -- <command>` runs it with serial and UDP only.

## Bluetooth

`scan` lists the devices that advertise the SMP service. `--bluetooth` takes the name a device advertises, or the Id that `scan` prints.

## Serial ports

`--rtscts` turns on RTS and CTS. The USB serial port of a Nordic development kit loses data from a line longer than 64 bytes without them, and the device's UART must have `hw-flow-control` in its devicetree.

`--frame-length` is the device's `CONFIG_MCUMGR_TRANSPORT_NETBUF_SIZE`. The default is 256 for a serial port and 1024 for UDP.
