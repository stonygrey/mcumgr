// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive;
using System.Reactive.Concurrency;
using System.Reactive.Linq;

using ReactiveUI.Reactive;

using StonyGrey.McuMgr.Sample.Services;
using StonyGrey.McuMgr.Core;

namespace StonyGrey.McuMgr.Sample.ViewModels;

/// <summary>The commands of one group, under the group's name.</summary>
public sealed class CommandGroup(string name, IEnumerable<DeviceCommand> commands) : List<DeviceCommand>(commands)
{
    public string Name { get; } = name;
}

/// <summary>The connected device: its state, the firmware update, and the list of commands.</summary>
public sealed class DeviceViewModel : ReactiveObject
{
    private readonly IDeviceSession _session;
    private readonly IFirmwareUpdateService _updates;
    private readonly IFileService _files;
    private SessionState _state;
    private FirmwareUpdateState _update;
    private string _updateStatus;
    private McuMgrImage? _image;
    private string _imageName = "No image chosen";

    public DeviceViewModel(IDeviceSession session, IFirmwareUpdateService updates, IFileService files)
    {
        _session = session;
        _updates = updates;
        _files = files;

        _state = session.State;
        _update = updates.State;
        _updateStatus = Describe(updates.State);
        Ui.Bind(session, state => State = state);
        Ui.Bind(updates, update =>
        {
            Update = update;
            UpdateStatus = Describe(update);
        });

        var idle = updates.Select(u => !u.IsRunning).ObserveOn(Ui.Scheduler);
        var ready = this.WhenAnyValue(x => x.ImageName).CombineLatest(idle, (_, isIdle) => isIdle && _image is not null).ObserveOn(Ui.Scheduler);

        ChooseImage = ReactiveCommand.CreateFromTask(Choose, idle, Ui.Scheduler);
        StartUpdate = ReactiveCommand.CreateFromTask(() => _updates.Update(new Dictionary<int, McuMgrImage> { [0] = _image! }), ready, Ui.Scheduler);
        CancelUpdate = ReactiveCommand.Create(_updates.Cancel, updates.Select(u => u.IsRunning).ObserveOn(Ui.Scheduler), Ui.Scheduler);
        Disconnect = ReactiveCommand.CreateFromTask(_session.Close, outputScheduler: Ui.Scheduler);
    }

    public IReadOnlyList<CommandGroup> Groups { get; } = [.. DeviceCommands.All.GroupBy(c => c.Group).Select(g => new CommandGroup(g.Key, g))];

    public SessionState State
    {
        get => _state;
        private set => this.RaiseAndSetIfChanged(ref _state, value);
    }

    public FirmwareUpdateState Update
    {
        get => _update;
        private set => this.RaiseAndSetIfChanged(ref _update, value);
    }

    public string UpdateStatus
    {
        get => _updateStatus;
        private set => this.RaiseAndSetIfChanged(ref _updateStatus, value);
    }

    public string ImageName
    {
        get => _imageName;
        private set => this.RaiseAndSetIfChanged(ref _imageName, value);
    }

    public ReactiveCommand<Unit, Unit> ChooseImage { get; }

    public ReactiveCommand<Unit, Unit> StartUpdate { get; }

    public ReactiveCommand<Unit, Unit> CancelUpdate { get; }

    public ReactiveCommand<Unit, Unit> Disconnect { get; }

    /// <summary>The view model of one command's page.</summary>
    public CommandViewModel Open(DeviceCommand command) => new(command, _session, _files);

    private static string Describe(FirmwareUpdateState update) => update switch
    {
        { Error: { } error } => error,
        { Completed: true } => $"Version {update.Version} is installed and confirmed. The update took {update.Elapsed.TotalSeconds:F0} s.",
        { IsRunning: true, Progress: { Step: FirmwareUpdateStep.Uploading } progress } => $"Uploading {update.Version}: {progress.BytesSent / 1024} of {progress.ImageLength / 1024} kB",
        { IsRunning: true, Progress: { } progress } => $"{progress.Step} {update.Version}",
        { IsRunning: true } => "Starting",
        _ => string.Empty,
    };

    private async Task Choose()
    {
        if (await _files.Pick().ConfigureAwait(false) is not { } file)
        {
            return;
        }

        try
        {
            var image = McuMgrImage.Parse(file.Content);
            Ui.Scheduler.Schedule(() =>
            {
                _image = image;
                ImageName = $"{file.Name}, version {image.Version}";
            });
        }
        catch (FormatException ex)
        {
            Ui.Scheduler.Schedule(() =>
            {
                _image = null;
                ImageName = $"{file.Name}: {ex.Message}";
            });
        }
    }
}
