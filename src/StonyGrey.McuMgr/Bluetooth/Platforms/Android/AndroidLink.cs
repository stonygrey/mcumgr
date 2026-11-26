// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using Android.Bluetooth;

using JavaUuid = Java.Util.UUID;

namespace StonyGrey.McuMgr.Bluetooth;

/// <summary>
/// The Android connection: connect by address, request the MTU, discover the
/// services, and enable notifications of the SMP characteristic.
/// </summary>
internal sealed class AndroidLink : GattLink
{
    private static readonly JavaUuid Service = JavaUuid.FromString(SmpService.Service.ToString())!;
    private static readonly JavaUuid Characteristic = JavaUuid.FromString(SmpService.Characteristic.ToString())!;
    private static readonly JavaUuid ClientConfiguration = JavaUuid.FromString("00002902-0000-1000-8000-00805f9b34fb")!;

    /// <summary>The largest ATT MTU, which Android 14 requests whatever value is passed.</summary>
    private const int RequestedMtu = 517;

    private readonly string _address;
    private readonly GattCallback _callback;
    private BluetoothGatt? _gatt;
    private BluetoothGattCharacteristic? _characteristic;
    private TaskCompletionSource? _connected;
    private TaskCompletionSource? _mtuChanged;
    private TaskCompletionSource? _discovered;
    private TaskCompletionSource? _subscribed;
    private TaskCompletionSource? _written;
    private TaskCompletionSource? _disconnected;
    private volatile int _mtu = 23;

    public AndroidLink(string address)
    {
        _address = address;
        _callback = new GattCallback(this);
    }

    public override int MaxValueLength => _mtu - 3;

    public override async Task Connect(CancellationToken cancellationToken)
    {
        using var device = McuMgrBluetooth.Adapter().GetRemoteDevice(_address)
            ?? throw new IOException($"'{_address}' is not a device address.");

        _connected = NewSignal();
        _gatt = device.ConnectGatt(Android.App.Application.Context, autoConnect: false, _callback, BluetoothTransports.Le)
            ?? throw new IOException("The connection could not be started.");
        await _connected.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

        // Android keeps a connection interval of 30 to 50 ms unless the
        // application asks for this priority, which gives 7.5 to 15 ms.
        _gatt.RequestConnectionPriority(GattConnectionPriority.High);

        _mtuChanged = NewSignal();
        if (_gatt.RequestMtu(RequestedMtu))
        {
            await _mtuChanged.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        _discovered = NewSignal();
        if (!_gatt.DiscoverServices())
        {
            throw new IOException("Service discovery could not be started.");
        }

        await _discovered.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

        _characteristic = _gatt.GetService(Service)?.GetCharacteristic(Characteristic)
            ?? throw new IOException("The device does not have the SMP service.");
        var descriptor = _characteristic.GetDescriptor(ClientConfiguration);
        if (!_gatt.SetCharacteristicNotification(_characteristic, true) || descriptor is null)
        {
            throw new IOException("Notifications of the SMP characteristic could not be enabled.");
        }

        _subscribed = NewSignal();
        var enable = BluetoothGattDescriptor.EnableNotificationValue!.ToArray();
        bool started;
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            started = _gatt.WriteDescriptor(descriptor, enable) == (int)CurrentBluetoothStatusCodes.Success;
        }
        else
        {
#pragma warning disable CA1422 // The call that Android 12 and earlier have.
            descriptor.SetValue(enable);
            started = _gatt.WriteDescriptor(descriptor);
#pragma warning restore CA1422
        }

        if (!started)
        {
            throw new IOException("Notifications of the SMP characteristic could not be enabled.");
        }

        await _subscribed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async Task Write(byte[] value, CancellationToken cancellationToken)
    {
        if (_gatt is not { } gatt || _characteristic is not { } characteristic)
        {
            throw new IOException("The connection is closed.");
        }

        // Android calls OnCharacteristicWrite for a write without response
        // once it has passed the value to the controller.
        _written = NewSignal();
        bool started;
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            started = gatt.WriteCharacteristic(characteristic, value, (int)GattWriteType.NoResponse) == (int)CurrentBluetoothStatusCodes.Success;
        }
        else
        {
#pragma warning disable CA1422 // The call that Android 12 and earlier have.
            characteristic.SetValue(value);
            characteristic.WriteType = GattWriteType.NoResponse;
            started = gatt.WriteCharacteristic(characteristic);
#pragma warning restore CA1422
        }

        if (!started)
        {
            throw new IOException("The write could not be started.");
        }

        await _written.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _gatt, null) is not { } gatt)
        {
            return;
        }

        try
        {
            if (_connected is { Task.IsCompletedSuccessfully: true })
            {
                _disconnected = NewSignal();
                gatt.Disconnect();
                await _disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is TimeoutException or Java.Lang.Exception)
        {
            // Android did not report the disconnection. Close() releases the
            // connection either way.
        }

        gatt.Close();
        gatt.Dispose();
        _callback.Dispose();
    }

    private void ConnectionStateChanged(GattStatus status, ProfileState state)
    {
        if (state == ProfileState.Connected && status == GattStatus.Success)
        {
            _connected?.TrySetResult();
            return;
        }

        if (state != ProfileState.Disconnected)
        {
            return;
        }

        var closed = new IOException($"The connection closed ({status}).");
        _connected?.TrySetException(closed);
        _mtuChanged?.TrySetException(closed);
        _discovered?.TrySetException(closed);
        _subscribed?.TrySetException(closed);
        _written?.TrySetException(closed);
        _disconnected?.TrySetResult();
        OnClosed();
    }

    private void MtuChanged(int mtu, GattStatus status)
    {
        // A device that refuses the request keeps the default of 23.
        if (status == GattStatus.Success)
        {
            _mtu = mtu;
        }

        _mtuChanged?.TrySetResult();
    }

    private static void Complete(TaskCompletionSource? signal, GattStatus status, string operation)
    {
        if (status == GattStatus.Success)
        {
            signal?.TrySetResult();
        }
        else
        {
            signal?.TrySetException(new IOException($"{operation} failed ({status})."));
        }
    }

    private sealed class GattCallback(AndroidLink link) : BluetoothGattCallback
    {
        public override void OnConnectionStateChange(BluetoothGatt? gatt, GattStatus status, ProfileState newState)
            => link.ConnectionStateChanged(status, newState);

        public override void OnMtuChanged(BluetoothGatt? gatt, int mtu, GattStatus status)
            => link.MtuChanged(mtu, status);

        public override void OnServicesDiscovered(BluetoothGatt? gatt, GattStatus status)
            => Complete(link._discovered, status, "Service discovery");

        public override void OnDescriptorWrite(BluetoothGatt? gatt, BluetoothGattDescriptor? descriptor, GattStatus status)
            => Complete(link._subscribed, status, "Enabling notifications");

        public override void OnCharacteristicWrite(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic, GattStatus status)
            => Complete(link._written, status, "The write");

        // Android 13 and later call this overload with the value.
        public override void OnCharacteristicChanged(BluetoothGatt gatt, BluetoothGattCharacteristic characteristic, byte[] value)
            => link.OnValue(value);

        // Android 13 and later call this overload too, so it acts only on
        // earlier versions.
        public override void OnCharacteristicChanged(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                return;
            }

#pragma warning disable CA1422 // The call that Android 12 and earlier have.
            if (characteristic?.GetValue() is { } value)
            {
                link.OnValue(value);
            }
#pragma warning restore CA1422
        }
    }
}
