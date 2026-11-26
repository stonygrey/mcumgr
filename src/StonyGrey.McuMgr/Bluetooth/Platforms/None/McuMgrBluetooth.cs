// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Bluetooth;

/// <summary>
/// The target with no platform, which a library that is shared between
/// platforms compiles against. It has no Bluetooth API to call.
/// </summary>
public sealed partial class McuMgrBluetooth
{
    private partial IObservable<BluetoothDevice> ScanCore(bool smpServiceOnly)
        => throw new PlatformNotSupportedException("Bluetooth needs the Android, iOS, macOS or Windows target.");

    private partial GattLink CreateLink(BluetoothDevice device)
        => throw new PlatformNotSupportedException("Bluetooth needs the Android, iOS, macOS or Windows target.");
}
