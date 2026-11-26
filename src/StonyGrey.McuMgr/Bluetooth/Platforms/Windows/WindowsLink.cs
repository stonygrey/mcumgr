// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices.WindowsRuntime;

using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Radios;

namespace StonyGrey.McuMgr.Bluetooth;

/// <summary>
/// The Windows connection. Windows has no call that connects or disconnects:
/// the first GATT request that is not answered from its cache opens the
/// connection, and disposing the device and service objects closes it.
/// </summary>
internal sealed class WindowsLink(ulong address, BluetoothAddressType addressType) : GattLink
{
    private BluetoothLEDevice? _device;
    private GattDeviceService? _service;
    private GattCharacteristic? _characteristic;

    public override int MaxValueLength => (_service?.Session.MaxPduSize ?? 23) - 3;

    public override async Task Connect(CancellationToken cancellationToken)
    {
        _device = await BluetoothLEDevice.FromBluetoothAddressAsync(address, addressType).AsTask(cancellationToken).ConfigureAwait(false)
            ?? throw new IOException(await Unavailable(cancellationToken).ConfigureAwait(false) ?? "Windows did not find the device.");
        _device.ConnectionStatusChanged += ConnectionStatusChanged;

        var services = await _device.GetGattServicesForUuidAsync(SmpService.Service, BluetoothCacheMode.Uncached).AsTask(cancellationToken).ConfigureAwait(false);
        if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
        {
            throw new IOException($"The device does not have the SMP service ({services.Status}).");
        }

        _service = services.Services[0];
        var characteristics = await _service.GetCharacteristicsForUuidAsync(SmpService.Characteristic, BluetoothCacheMode.Uncached).AsTask(cancellationToken).ConfigureAwait(false);
        if (characteristics.Status != GattCommunicationStatus.Success || characteristics.Characteristics.Count == 0)
        {
            throw new IOException($"The device does not have the SMP characteristic ({characteristics.Status}).");
        }

        _characteristic = characteristics.Characteristics[0];
        _characteristic.ValueChanged += ValueChanged;
        var subscribed = await _characteristic
            .WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify)
            .AsTask(cancellationToken)
            .ConfigureAwait(false);
        if (subscribed != GattCommunicationStatus.Success)
        {
            throw new IOException($"Notifications of the SMP characteristic could not be enabled ({subscribed}).");
        }
    }

    public override async Task Write(byte[] value, CancellationToken cancellationToken)
    {
        if (_characteristic is not { } characteristic)
        {
            throw new IOException("The connection is closed.");
        }

        var status = await characteristic.WriteValueAsync(value.AsBuffer(), GattWriteOption.WriteWithoutResponse).AsTask(cancellationToken).ConfigureAwait(false);
        if (status != GattCommunicationStatus.Success)
        {
            throw new IOException($"The write failed ({status}).");
        }
    }

    public override ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _characteristic, null) is { } characteristic)
        {
            characteristic.ValueChanged -= ValueChanged;
        }

        Interlocked.Exchange(ref _service, null)?.Dispose();
        if (Interlocked.Exchange(ref _device, null) is { } device)
        {
            device.ConnectionStatusChanged -= ConnectionStatusChanged;
            device.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Why the computer's Bluetooth cannot be used, or null when it is on.
    /// Windows gives no device object while Bluetooth is turned off, and
    /// does not say why.
    /// </summary>
    private static async Task<string?> Unavailable(CancellationToken cancellationToken)
    {
        if (await BluetoothAdapter.GetDefaultAsync().AsTask(cancellationToken).ConfigureAwait(false) is not { } adapter)
        {
            return "Bluetooth is unavailable: the computer has no Bluetooth adapter.";
        }

        var radio = await adapter.GetRadioAsync().AsTask(cancellationToken).ConfigureAwait(false);
        return radio is { State: RadioState.On } ? null : "Bluetooth is turned off.";
    }

    private void ValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
        => OnValue(args.CharacteristicValue.ToArray());

    private void ConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
        {
            OnClosed();
        }
    }
}
