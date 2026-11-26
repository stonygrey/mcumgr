// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive;
using System.Reactive.Subjects;

namespace StonyGrey.McuMgr.Bluetooth;

/// <summary>
/// One connection to a device's SMP characteristic, which each platform
/// implements with its own GATT API. An instance connects once. The transport
/// creates a new one for each connection.
/// </summary>
internal abstract class GattLink : IAsyncDisposable
{
    private readonly Subject<byte[]> _values = new();
    private readonly AsyncSubject<Unit> _closed = new();

    /// <summary>The longest value one write without response carries, which is the ATT MTU less 3 bytes.</summary>
    public abstract int MaxValueLength { get; }

    /// <summary>The values the device notifies, in order.</summary>
    public IObservable<byte[]> Values => _values;

    /// <summary>Produces one item when the connection has closed, also to a subscriber that arrives later.</summary>
    public IObservable<Unit> Closed => _closed;

    /// <summary>Connects, finds the SMP characteristic, and enables its notifications.</summary>
    public abstract Task Connect(CancellationToken cancellationToken);

    /// <summary>
    /// Writes one value without response. The task completes when the
    /// platform has room for the next value.
    /// </summary>
    public abstract Task Write(byte[] value, CancellationToken cancellationToken);

    /// <summary>Disconnects and releases the platform's objects.</summary>
    public abstract ValueTask DisposeAsync();

    protected void OnValue(byte[] value) => _values.OnNext(value);

    protected void OnClosed()
    {
        _closed.OnNext(Unit.Default);
        _closed.OnCompleted();
    }

    protected static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
