<!-- Copyright © 2026 Stony Grey LLC. SPDX-License-Identifier: MIT -->

# StonyGrey.McuMgr

An MCUmgr client for .NET. MCUmgr is the device management protocol of Zephyr and the nRF Connect SDK. A host uses it to update a device's firmware, and to read and change the device's state: its images, files, settings, statistics, and shell.

The client is written in C# and has no native code. It runs wherever .NET runs, and its Bluetooth transport covers Android, iOS, macOS, and Windows.

`StonyGrey.McuMgr` (`src/StonyGrey.McuMgr`) is the NuGet package: the SMP protocol, the eight command groups Zephyr serves, firmware update for MCUboot, and the serial, UDP, and Bluetooth transports. `smith` (`src/StonyGrey.McuMgr.Cli`) is a command-line tool built on it. It is not a package: `lib/publish-smith` builds it for macOS or Windows. Each directory's README has the usage.

## Status

Bluetooth has run against Nordic's nRF54L15 and nRF52840 kits from macOS, Android, iOS, and Windows, and the serial transport from macOS. The UDP transport has not run against a device.

The library does not implement SUIT, the log, crash, run, and split groups, or Bluetooth on Linux.

`firmware/smp_server` is the Zephyr test server. Its image is signed with MCUboot's published development key, and it must not be shipped. `tests/McuMgr.Check` erases the storage partition of the device it connects to.
