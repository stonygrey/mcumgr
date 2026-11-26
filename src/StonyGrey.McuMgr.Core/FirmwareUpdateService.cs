// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive.Linq;
using System.Reactive.Subjects;

namespace StonyGrey.McuMgr.Core;

/// <summary>
/// The update in progress, or the result of the last one. <see cref="Error"/>
/// is the reason the last update stopped, and null after one that completed.
/// </summary>
public sealed record FirmwareUpdateState(bool IsRunning, FirmwareUpdateProgress? Progress, string? Version, TimeSpan Elapsed, string? Error, bool Completed)
{
    public static readonly FirmwareUpdateState Idle = new(false, null, null, TimeSpan.Zero, null, false);

    /// <summary>The part of the image that is uploaded, from 0 to 1.</summary>
    public double Fraction => Progress is { ImageLength: > 0 } p ? (double)p.BytesSent / p.ImageLength : 0;
}

/// <summary>Installs images on the session's device. The state is the sequence the service implements.</summary>
public interface IFirmwareUpdateService : IObservable<FirmwareUpdateState>
{
    FirmwareUpdateState State { get; }

    /// <summary>
    /// Starts an update. The key of each image is its image number. The task
    /// completes when the update ends, whatever the result. A call made while
    /// an update is running starts nothing and returns that update's task.
    /// </summary>
    Task Update(IReadOnlyDictionary<int, McuMgrImage> images);

    void Cancel();
}

public sealed class FirmwareUpdateService(IDeviceSession session) : IFirmwareUpdateService, IDisposable
{
    private readonly BehaviorSubject<FirmwareUpdateState> _state = new(FirmwareUpdateState.Idle);
    private IDisposable? _update;
    private Task _ended = Task.CompletedTask;

    public FirmwareUpdateState State => _state.Value;

    public IDisposable Subscribe(IObserver<FirmwareUpdateState> observer) => _state.Subscribe(observer);

    public Task Update(IReadOnlyDictionary<int, McuMgrImage> images)
    {
        if (State.IsRunning)
        {
            return _ended;
        }

        if (session.Transport is not { } transport)
        {
            _state.OnNext(FirmwareUpdateState.Idle with { Error = "No device is connected." });
            return Task.CompletedTask;
        }

        var version = string.Join(", ", images.OrderBy(i => i.Key).Select(i => i.Value.Version));
        var started = DateTime.UtcNow;
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ended = ended.Task;
        FirmwareUpdateState Running(FirmwareUpdateProgress? progress) => new(true, progress, version, DateTime.UtcNow - started, null, false);

        _state.OnNext(Running(null));
        _update = new FirmwareUpdater(transport).Update(images).Finally(() => ended.TrySetResult()).Subscribe(
            progress => _state.OnNext(Running(progress)),
            error => _state.OnNext(Running(State.Progress) with { IsRunning = false, Error = error.Message }),
            () => _state.OnNext(Running(State.Progress) with { IsRunning = false, Completed = true }));
        return ended.Task;
    }

    public void Cancel()
    {
        if (State.IsRunning)
        {
            _update?.Dispose();
            _state.OnNext(State with { IsRunning = false, Error = "The update was cancelled." });
        }
    }

    public void Dispose()
    {
        _update?.Dispose();
        _state.Dispose();
    }
}
