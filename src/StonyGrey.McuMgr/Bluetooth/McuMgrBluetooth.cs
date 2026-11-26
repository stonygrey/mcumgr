// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Bluetooth;

public interface IMcuMgrBluetooth
{
    /// <summary>
    /// The advertisements received while the sequence is subscribed to. The
    /// scan starts on subscription and stops when the subscription is
    /// disposed. A device appears once for each advertisement, so a list of
    /// devices keeps the latest item for each <see cref="BluetoothDevice.Id"/>.
    /// With <paramref name="smpServiceOnly"/> false, the scan also returns
    /// devices that do not advertise the SMP service. One scan runs at a time.
    /// </summary>
    IObservable<BluetoothDevice> Scan(bool smpServiceOnly = true);

    /// <summary>
    /// Connects to a device and returns the transport for it. The transport
    /// connects again by itself when a command is sent after the connection
    /// has closed, which is how the device is reached after it resets.
    /// </summary>
    Task<BluetoothTransport> Connect(BluetoothDevice device, BluetoothTransportOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Bluetooth Low Energy access to devices that have Zephyr's SMP service. The
/// class has no state that belongs to one device, so an application registers
/// one instance. It does not request the platform's Bluetooth permissions:
/// the application does that before it scans or connects.
/// </summary>
public sealed partial class McuMgrBluetooth : IMcuMgrBluetooth
{
    public IObservable<BluetoothDevice> Scan(bool smpServiceOnly = true) => ScanCore(smpServiceOnly);

    public async Task<BluetoothTransport> Connect(BluetoothDevice device, BluetoothTransportOptions? options = null, CancellationToken cancellationToken = default)
    {
        var transport = new BluetoothTransport(() => CreateLink(device), options ?? new BluetoothTransportOptions());
        try
        {
            await transport.Open(cancellationToken).ConfigureAwait(false);
            return transport;
        }
        catch
        {
            await transport.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private partial IObservable<BluetoothDevice> ScanCore(bool smpServiceOnly);

    private partial GattLink CreateLink(BluetoothDevice device);
}
