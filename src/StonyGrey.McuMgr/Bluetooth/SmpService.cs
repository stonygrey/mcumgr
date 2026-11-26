// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Bluetooth;

/// <summary>
/// The GATT service of Zephyr's Bluetooth MCUmgr transport. A request is
/// written to the characteristic, and the reply arrives as notifications of
/// the same characteristic.
/// </summary>
public static class SmpService
{
    public static readonly Guid Service = new("8D53DC1D-1DB7-4CD3-868B-8A527460AA84");

    public static readonly Guid Characteristic = new("DA2E7828-FBCE-4E01-AE9E-261174997C48");
}
