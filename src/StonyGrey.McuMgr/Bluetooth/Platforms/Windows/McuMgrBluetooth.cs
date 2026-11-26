// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Runtime.InteropServices;

using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;

namespace StonyGrey.McuMgr.Bluetooth;

public sealed partial class McuMgrBluetooth
{
    /// <summary>
    /// The signal strength of the event Windows raises for an address that has
    /// been silent for 60 s. That event is not an advertisement.
    /// </summary>
    private const int OutOfRangeDbm = -127;

    /// <summary>ERROR_NOT_READY as an HRESULT, which Windows returns while Bluetooth is turned off.</summary>
    private const int RadioOff = unchecked((int)0x800710DF);

    private partial IObservable<BluetoothDevice> ScanCore(bool smpServiceOnly)
        => Observable.Create<BluetoothDevice>(observer =>
        {
            // Windows reports an advertisement and its scan response as two
            // events. A Zephyr device has the service in the first and the
            // name in the second, so both are kept for each address.
            var withService = new HashSet<ulong>();
            var names = new Dictionary<ulong, string>();
            var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };

            // The low latency scan listens for the whole of each scan
            // interval, so a device is reported sooner. ScanParameters is in
            // Windows 11 24H2 (10.0.26100). An older system keeps the
            // default scan.
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            {
                watcher.ScanParameters = BluetoothLEAdvertisementScanParameters.LowLatency();
            }

            watcher.Received += (_, args) =>
            {
                if (args.RawSignalStrengthInDBm <= OutOfRangeDbm)
                {
                    return;
                }

                string name;
                lock (names)
                {
                    if (args.Advertisement.ServiceUuids.Contains(SmpService.Service))
                    {
                        withService.Add(args.BluetoothAddress);
                    }

                    if (!string.IsNullOrEmpty(args.Advertisement.LocalName))
                    {
                        names[args.BluetoothAddress] = args.Advertisement.LocalName;
                    }

                    if (smpServiceOnly && !withService.Contains(args.BluetoothAddress))
                    {
                        return;
                    }

                    name = names.GetValueOrDefault(args.BluetoothAddress, string.Empty);
                }

                observer.OnNext(new BluetoothDevice(Format(args.BluetoothAddress), name, args.RawSignalStrengthInDBm)
                {
                    RandomAddress = args.BluetoothAddressType == BluetoothAddressType.Random,
                });
            };
            watcher.Stopped += (_, args) =>
            {
                if (args.Error != BluetoothError.Success)
                {
                    observer.OnError(new IOException($"The scan stopped: {args.Error}."));
                }
            };

            // Start throws when the computer's Bluetooth is turned off or it
            // has none.
            try
            {
                watcher.Start();
            }
            catch (Exception ex) when (ex.HResult == RadioOff)
            {
                observer.OnError(new IOException("Bluetooth is turned off."));
                return Disposable.Empty;
            }
            catch (COMException ex)
            {
                observer.OnError(new IOException($"Bluetooth is unavailable: {ex.Message}", ex));
                return Disposable.Empty;
            }

            return Disposable.Create(watcher.Stop);
        });

    private partial GattLink CreateLink(BluetoothDevice device)
        => new WindowsLink(Convert.ToUInt64(device.Id.Replace(":", string.Empty), 16), device.RandomAddress ? BluetoothAddressType.Random : BluetoothAddressType.Public);

    private static string Format(ulong address)
        => string.Join(":", Enumerable.Range(0, 6).Reverse().Select(i => ((address >> (8 * i)) & 0xFF).ToString("X2")));
}
