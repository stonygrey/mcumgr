// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive.Linq;
using System.Reactive.Subjects;

using StonyGrey.McuMgr.Bluetooth;
using StonyGrey.McuMgr.Core;

namespace StonyGrey.McuMgr.Sample.Services;

/// <summary>The devices the scan has found, strongest signal first. <see cref="Error"/> is why the last scan stopped by itself.</summary>
public sealed record ScanState(IReadOnlyList<BluetoothDevice> Found, bool IsScanning, string? Error)
{
    public static readonly ScanState Empty = new([], false, null);
}

/// <summary>The Bluetooth scan, and the connection that gives the session its transport. The state is the sequence the service implements.</summary>
public interface IScanService : IObservable<ScanState>
{
    ScanState State { get; }

    void Start();

    void Stop();

    Task Connect(BluetoothDevice device, CancellationToken cancellationToken = default);
}

public sealed class ScanService(IMcuMgrBluetooth bluetooth, IDeviceSession session) : IScanService, IDisposable
{
    private readonly BehaviorSubject<ScanState> _state = new(ScanState.Empty);
    private readonly Dictionary<string, BluetoothDevice> _found = [];
    private IDisposable? _scan;

    public ScanState State => _state.Value;

    public IDisposable Subscribe(IObserver<ScanState> observer) => _state.Subscribe(observer);

    public void Start()
    {
        if (_scan is not null)
        {
            return;
        }

        _found.Clear();
        _state.OnNext(new ScanState([], true, null));

        // A device advertises several times a second. The list is published
        // twice a second at most.
        _scan = bluetooth.Scan()
            .Do(device => _found[device.Id] = device)
            .Sample(TimeSpan.FromMilliseconds(500))
            .Subscribe(
                _ => _state.OnNext(State with { Found = [.. _found.Values.OrderByDescending(d => d.Rssi)] }),
                error =>
                {
                    _scan = null;
                    _state.OnNext(State with { IsScanning = false, Error = error.Message });
                });
    }

    public void Stop()
    {
        _scan?.Dispose();
        _scan = null;
        _state.OnNext(State with { IsScanning = false });
    }

    public async Task Connect(BluetoothDevice device, CancellationToken cancellationToken = default)
    {
        Stop();

        // With no frame length given, a frame is no longer than one GATT
        // write, which any device accepts. The firmware update reads the
        // device's buffer size and keeps each frame within both.
        var transport = await bluetooth.Connect(device, cancellationToken: cancellationToken).ConfigureAwait(false);
        await session.Open(device.Name.Length > 0 ? device.Name : device.Id, transport).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _scan?.Dispose();
        _state.Dispose();
    }
}
