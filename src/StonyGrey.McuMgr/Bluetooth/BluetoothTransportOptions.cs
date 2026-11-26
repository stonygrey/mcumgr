// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Bluetooth;

public sealed record BluetoothTransportOptions
{
    /// <summary>
    /// The longest frame to send. With no value, a frame is no longer than
    /// one GATT write, which a device built with Zephyr's defaults reads as
    /// one whole frame. A device built with
    /// <c>CONFIG_MCUMGR_TRANSPORT_BT_REASSEMBLY</c> joins a frame from several
    /// writes, and for such a device this is its MCUmgr buffer size
    /// (<c>CONFIG_MCUMGR_TRANSPORT_NETBUF_SIZE</c>). A longer frame carries a
    /// larger upload chunk, which shortens a firmware update.
    /// </summary>
    public int? MaxFrameLength { get; init; }

    /// <summary>How long a reply may take. Erasing flash for the first chunk of an upload is the slowest request.</summary>
    public TimeSpan ReplyTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long to keep trying to connect. MCUboot exchanges the two image
    /// slots before the device advertises again after an update, which takes
    /// up to a minute on a large image.
    /// </summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(90);
}
