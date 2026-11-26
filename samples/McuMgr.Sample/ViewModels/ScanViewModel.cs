// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive;
using System.Reactive.Concurrency;
using System.Reactive.Linq;

using ReactiveUI.Reactive;

using StonyGrey.McuMgr.Bluetooth;
using StonyGrey.McuMgr.Core;
using StonyGrey.McuMgr.Sample.Services;

namespace StonyGrey.McuMgr.Sample.ViewModels;

public sealed class ScanViewModel : ReactiveObject
{
    private readonly IScanService _scan;
    private ScanState _state;
    private bool _isConnecting;
    private string _status = "Scan for devices that have the MCUmgr service.";

    public ScanViewModel(IScanService scan, IDeviceSession session)
    {
        _scan = scan;
        _state = scan.State;
        Ui.Bind(scan, state => State = state);

        ToggleScan = ReactiveCommand.Create(
            () =>
            {
                if (State.IsScanning)
                {
                    _scan.Stop();
                }
                else
                {
                    _scan.Start();
                }
            },
            outputScheduler: Ui.Scheduler);

        // The result is true when the device is connected, and the page then
        // shows the device.
        Connect = ReactiveCommand.CreateFromTask<BluetoothDevice, bool>(
            async device =>
            {
                Show($"Connecting to {Name(device)}…");
                try
                {
                    await _scan.Connect(device).ConfigureAwait(false);
                    Show($"Connected to {Name(device)}.");
                    return true;
                }
                catch (Exception ex)
                {
                    Show($"The connection failed: {ex.Message}");
                    return false;
                }
            },
            outputScheduler: Ui.Scheduler);

        Ui.Bind(Connect.IsExecuting, connecting => IsConnecting = connecting);
        // The session closes when the user leaves the device page.
        session.DistinctUntilChanged().Skip(1).Where(s => s.Name is null).Subscribe(_ => Show("The connection is closed."));
        scan.Select(s => s.Error).Where(e => e is not null).Subscribe(e => Show($"The scan stopped: {e}"));
    }

    public ScanState State
    {
        get => _state;
        private set => this.RaiseAndSetIfChanged(ref _state, value);
    }

    public bool IsConnecting
    {
        get => _isConnecting;
        private set => this.RaiseAndSetIfChanged(ref _isConnecting, value);
    }

    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    public ReactiveCommand<Unit, Unit> ToggleScan { get; }

    public ReactiveCommand<BluetoothDevice, bool> Connect { get; }

    /// <summary>The device's advertised name, or its identifier when it advertises none.</summary>
    public static string Name(BluetoothDevice device) => device.Name.Length > 0 ? device.Name : device.Id;

    private void Show(string status) => Ui.Scheduler.Schedule(() => Status = status);
}
