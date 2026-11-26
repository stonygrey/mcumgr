// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using CoreBluetooth;
using Foundation;

namespace StonyGrey.McuMgr.Bluetooth;

/// <summary>
/// The CoreBluetooth connection: retrieve the peripheral by its identifier,
/// connect, discover the SMP characteristic, and enable its notifications.
/// </summary>
internal sealed class AppleLink : GattLink
{
    private static readonly CBUUID Service = CBUUID.FromString(SmpService.Service.ToString());
    private static readonly CBUUID Characteristic = CBUUID.FromString(SmpService.Characteristic.ToString());

    private readonly McuMgrBluetooth _bluetooth;
    private readonly string _identifier;
    private readonly PeripheralDelegate _delegate;
    private CBPeripheral? _peripheral;
    private CBCharacteristic? _characteristic;
    private TaskCompletionSource? _connected;
    private TaskCompletionSource? _services;
    private TaskCompletionSource? _characteristics;
    private TaskCompletionSource? _subscribed;
    private TaskCompletionSource? _ready;
    private readonly TaskCompletionSource _disconnected = NewSignal();

    public AppleLink(McuMgrBluetooth bluetooth, string identifier)
    {
        _bluetooth = bluetooth;
        _identifier = identifier;
        _delegate = new PeripheralDelegate(this);
    }

    // The length for a write with response is 512 on iOS whatever the MTU,
    // because CoreBluetooth sends a longer value as an ATT long write.
    public override int MaxValueLength
        => (int)(_peripheral?.GetMaximumWriteValueLength(CBCharacteristicWriteType.WithoutResponse) ?? 20);

    public override async Task Connect(CancellationToken cancellationToken)
    {
        await _bluetooth.Ready(cancellationToken).ConfigureAwait(false);
        var central = _bluetooth.Central;

        using var uuid = new NSUuid(_identifier);
        _peripheral = central.RetrievePeripheralsWithIdentifiers(uuid).FirstOrDefault()
            ?? throw new IOException($"CoreBluetooth has no device with the identifier {_identifier}.");
        _peripheral.Delegate = _delegate;
        _bluetooth.Register(_identifier, this);

        _connected = NewSignal();
        central.ConnectPeripheral(_peripheral);
        await _connected.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

        _services = NewSignal();
        _peripheral.DiscoverServices([Service]);
        await _services.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        var service = _peripheral.Services?.FirstOrDefault(s => s.UUID.Equals(Service))
            ?? throw new IOException("The device does not have the SMP service.");

        _characteristics = NewSignal();
        _peripheral.DiscoverCharacteristics([Characteristic], service);
        await _characteristics.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        _characteristic = service.Characteristics?.FirstOrDefault(c => c.UUID.Equals(Characteristic))
            ?? throw new IOException("The device does not have the SMP characteristic.");

        _subscribed = NewSignal();
        _peripheral.SetNotifyValue(true, _characteristic);
        await _subscribed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async Task Write(byte[] value, CancellationToken cancellationToken)
    {
        if (_peripheral is not { } peripheral || _characteristic is not { } characteristic)
        {
            throw new IOException("The connection is closed.");
        }

        // CoreBluetooth discards a write without response when its queue is
        // full. CanSendWriteWithoutResponse is false then, and the delegate
        // is called when there is room.
        while (!peripheral.CanSendWriteWithoutResponse)
        {
            _ready = NewSignal();
            if (peripheral.CanSendWriteWithoutResponse)
            {
                break;
            }

            await _ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        peripheral.WriteValue(NSData.FromArray(value), characteristic, CBCharacteristicWriteType.WithoutResponse);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _peripheral, null) is not { } peripheral)
        {
            return;
        }

        // This also cancels a connection that has not been made yet, which
        // CoreBluetooth would otherwise keep trying without limit.
        if (_connected is not null && !_disconnected.Task.IsCompleted)
        {
            _bluetooth.Central.CancelPeripheralConnection(peripheral);
            try
            {
                await _disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // CoreBluetooth did not report the disconnection.
            }
        }

        _bluetooth.Unregister(_identifier, this);
        peripheral.Delegate = null;
        _delegate.Dispose();
    }

    internal void Connected() => _connected?.TrySetResult();

    internal void Disconnected(NSError? error)
    {
        var closed = new IOException($"The connection closed{(error is null ? string.Empty : $": {error.LocalizedDescription}")}.");
        _connected?.TrySetException(closed);
        _services?.TrySetException(closed);
        _characteristics?.TrySetException(closed);
        _subscribed?.TrySetException(closed);
        _ready?.TrySetException(closed);
        _disconnected.TrySetResult();
        OnClosed();
    }

    private static void Complete(TaskCompletionSource? signal, NSError? error)
    {
        if (error is null)
        {
            signal?.TrySetResult();
        }
        else
        {
            signal?.TrySetException(new IOException(error.LocalizedDescription));
        }
    }

    private sealed class PeripheralDelegate(AppleLink link) : CBPeripheralDelegate
    {
        public override void DiscoveredService(CBPeripheral peripheral, NSError? error)
            => Complete(link._services, error);

        public override void DiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
            => Complete(link._characteristics, error);

        public override void UpdatedNotificationState(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
            => Complete(link._subscribed, error);

        public override void IsReadyToSendWriteWithoutResponse(CBPeripheral peripheral)
            => link._ready?.TrySetResult();

        public override void UpdatedCharacterteristicValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
        {
            if (error is null && characteristic.Value is { } value)
            {
                link.OnValue(value.ToArray());
            }
        }
    }
}
