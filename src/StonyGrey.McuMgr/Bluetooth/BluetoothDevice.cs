// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Bluetooth;

/// <summary>
/// One advertisement a scan received. <see cref="Id"/> is the device's
/// address on Android and Windows, and the identifier CoreBluetooth assigns
/// on iOS and macOS. <see cref="Name"/> is empty when the device advertises
/// none.
/// </summary>
public sealed record BluetoothDevice(string Id, string Name, int Rssi)
{
    /// <summary>
    /// Windows needs the address type to connect: true for a random address,
    /// which is what a Zephyr device has unless it was given a public one.
    /// </summary>
    internal bool RandomAddress { get; init; } = true;
}
