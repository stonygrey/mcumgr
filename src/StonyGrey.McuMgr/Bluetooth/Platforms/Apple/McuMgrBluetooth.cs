// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Reactive.Linq;
using System.Reactive.Subjects;

using CoreBluetooth;
using CoreFoundation;
using Foundation;

namespace StonyGrey.McuMgr.Bluetooth;

public sealed partial class McuMgrBluetooth
{
    private readonly Lock _sync = new();
    private readonly Subject<BluetoothDevice> _discovered = new();
    private readonly ConcurrentDictionary<string, AppleLink> _links = new();
    private CBCentralManager? _central;
    private CentralDelegate? _delegate;
    private TaskCompletionSource _poweredOn = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// The central manager, which is created at the first scan or connection,
    /// because iOS asks the user for the Bluetooth permission when it is
    /// created.
    /// </summary>
    internal CBCentralManager Central
    {
        get
        {
            lock (_sync)
            {
                if (_central is null)
                {
                    _delegate = new CentralDelegate(this);
                    _central = new CBCentralManager(_delegate, new DispatchQueue("com.stonygrey.mcumgr.bluetooth"));
                }

                return _central;
            }
        }
    }

    /// <summary>Completes when Bluetooth is on and the application is allowed to use it.</summary>
    internal Task Ready(CancellationToken cancellationToken)
    {
        _ = Central;
        lock (_sync)
        {
            return _poweredOn.Task.WaitAsync(cancellationToken);
        }
    }

    internal void Register(string identifier, AppleLink link) => _links[identifier] = link;

    internal void Unregister(string identifier, AppleLink link) => _links.TryRemove(new KeyValuePair<string, AppleLink>(identifier, link));

    private partial IObservable<BluetoothDevice> ScanCore(bool smpServiceOnly)
        => Observable.Create<BluetoothDevice>(async (observer, cancellationToken) =>
        {
            await Ready(cancellationToken).ConfigureAwait(false);
            var subscription = _discovered.Subscribe(observer);

            // CoreBluetooth reports a device once per scan unless duplicates
            // are allowed, and the signal strength of a device changes.
            Central.ScanForPeripherals(
                smpServiceOnly ? [CBUUID.FromString(SmpService.Service.ToString())] : null,
                new PeripheralScanningOptions { AllowDuplicatesKey = true });

            return () =>
            {
                subscription.Dispose();
                Central.StopScan();
            };
        });

    private partial GattLink CreateLink(BluetoothDevice device) => new AppleLink(this, device.Id);

    private void StateUpdated(CBManagerState state)
    {
        lock (_sync)
        {
            // A scan or a connection that starts while Bluetooth is off or
            // refused fails with the reason. One that starts while the
            // state is not known yet waits for it.
            switch (state)
            {
                case CBManagerState.PoweredOn:
                    Settle().TrySetResult();
                    break;

                case CBManagerState.PoweredOff:
                    Settle().TrySetException(new IOException("Bluetooth is turned off."));
                    break;

                case CBManagerState.Unsupported or CBManagerState.Unauthorized:
                    Settle().TrySetException(new IOException($"Bluetooth is unavailable: {state}."));
                    break;

                default:
                    Settle();
                    break;
            }
        }
    }

    /// <summary>The signal for the new state: the one in use while it is not completed, and a new one after that.</summary>
    private TaskCompletionSource Settle()
    {
        if (_poweredOn.Task.IsCompleted)
        {
            _poweredOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return _poweredOn;
    }

    private AppleLink? LinkOf(CBPeripheral peripheral)
        => _links.TryGetValue(peripheral.Identifier.AsString(), out var link) ? link : null;

    private sealed class CentralDelegate(McuMgrBluetooth owner) : CBCentralManagerDelegate
    {
        public override void UpdatedState(CBCentralManager central) => owner.StateUpdated(central.State);

        public override void DiscoveredPeripheral(CBCentralManager central, CBPeripheral peripheral, NSDictionary advertisementData, NSNumber RSSI)
        {
            var name = (advertisementData[CBAdvertisement.DataLocalNameKey] as NSString)?.ToString() ?? peripheral.Name ?? string.Empty;
            owner._discovered.OnNext(new BluetoothDevice(peripheral.Identifier.AsString(), name, RSSI.Int32Value));
        }

        public override void ConnectedPeripheral(CBCentralManager central, CBPeripheral peripheral)
            => owner.LinkOf(peripheral)?.Connected();

        public override void FailedToConnectPeripheral(CBCentralManager central, CBPeripheral peripheral, NSError? error)
            => owner.LinkOf(peripheral)?.Disconnected(error);

        public override void DisconnectedPeripheral(CBCentralManager central, CBPeripheral peripheral, NSError? error)
            => owner.LinkOf(peripheral)?.Disconnected(error);
    }
}
