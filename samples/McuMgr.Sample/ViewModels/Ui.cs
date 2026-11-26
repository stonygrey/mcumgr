// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive.Concurrency;

namespace StonyGrey.McuMgr.Sample.ViewModels;

internal static class Ui
{
    /// <summary>
    /// Runs what is scheduled on it on the application's main thread. The
    /// services publish from the threads the platform's Bluetooth API calls
    /// them on, and a bound property changes on the main thread only.
    /// </summary>
    public static readonly IScheduler Scheduler = new SynchronizationContextScheduler(new MainThreadContext());

    /// <summary>Calls <paramref name="set"/> on the main thread with each value of <paramref name="source"/>.</summary>
    public static IDisposable Bind<T>(IObservable<T> source, Action<T> set)
        => source.Subscribe(value => Scheduler.Schedule(() => set(value)));

    private sealed class MainThreadContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state)
            => MainThread.BeginInvokeOnMainThread(() => callback(state));
    }
}
