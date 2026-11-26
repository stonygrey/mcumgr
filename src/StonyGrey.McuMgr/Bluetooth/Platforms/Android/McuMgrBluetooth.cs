// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive.Disposables;
using System.Reactive.Linq;

using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.OS;

namespace StonyGrey.McuMgr.Bluetooth;

public sealed partial class McuMgrBluetooth
{
    internal static BluetoothAdapter Adapter()
    {
        var manager = Android.App.Application.Context.GetSystemService(Context.BluetoothService) as BluetoothManager;
        return manager?.Adapter is { IsEnabled: true } adapter
            ? adapter
            : throw new IOException("Bluetooth is unavailable or turned off.");
    }

    private partial IObservable<BluetoothDevice> ScanCore(bool smpServiceOnly)
        => Observable.Create<BluetoothDevice>(observer =>
        {
            var scanner = Adapter().BluetoothLeScanner ?? throw new IOException("Bluetooth is unavailable or turned off.");
            var callback = new Callback(observer);

            var filters = new List<ScanFilter>();
            if (smpServiceOnly)
            {
                using var builder = new ScanFilter.Builder();
                using var uuid = ParcelUuid.FromString(SmpService.Service.ToString());
                filters.Add(builder.SetServiceUuid(uuid)!.Build()!);
            }

            using var settingsBuilder = new ScanSettings.Builder();
            var settings = settingsBuilder.SetScanMode(Android.Bluetooth.LE.ScanMode.LowLatency)!.Build();
            try
            {
                scanner.StartScan(filters, settings, callback);
            }
            catch (Java.Lang.SecurityException ex)
            {
                throw new IOException("The BLUETOOTH_SCAN permission has not been granted.", ex);
            }

            return Disposable.Create(() =>
            {
                try
                {
                    scanner.StopScan(callback);
                }
                catch (Java.Lang.Exception)
                {
                    // Bluetooth was turned off, which had already stopped the scan.
                }

                callback.Dispose();
            });
        });

    private partial GattLink CreateLink(BluetoothDevice device) => new AndroidLink(device.Id);

    private sealed class Callback(IObserver<BluetoothDevice> observer) : ScanCallback
    {
        public override void OnScanResult(ScanCallbackType callbackType, ScanResult? result)
        {
            if (result?.Device?.Address is { } address)
            {
                observer.OnNext(new BluetoothDevice(address, result.ScanRecord?.DeviceName ?? string.Empty, result.Rssi));
            }
        }

        public override void OnScanFailed(ScanFailure errorCode)
            => observer.OnError(new IOException($"The scan failed: {errorCode}."));
    }
}
