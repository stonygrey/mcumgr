// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr;

/// <summary>
/// Carries MCUmgr frames to a device and back. A frame is an 8-byte SMP header
/// and a CBOR body. The library does not open connections: an implementation
/// connects when <see cref="Exchange"/> is called with no connection open,
/// which is how the device is reached again after it has reset.
/// </summary>
public interface IMcuMgrTransport
{
    /// <summary>The longest frame the transport carries in either direction.</summary>
    int MaxFrameLength { get; }

    /// <summary>
    /// True while a connection to the device is open. The value changes to
    /// false when the device resets, which <see cref="FirmwareUpdater"/> waits
    /// for before it reads the device's state again.
    /// </summary>
    IObservable<bool> Connected { get; }

    /// <summary>Sends one frame and returns the frame the device replies with.</summary>
    Task<byte[]> Exchange(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default);
}
