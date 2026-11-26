// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Reactive.Linq;
using System.Reactive.Subjects;

namespace StonyGrey.McuMgr.Bluetooth;

/// <summary>
/// MCUmgr over Bluetooth Low Energy. A request frame is written to the SMP
/// characteristic without response, in as many ATT values as it needs. The
/// reply arrives as one or more notifications, and is complete when the
/// length in its SMP header has arrived.
///
/// <see cref="McuMgrBluetooth.Connect"/> returns an instance that is
/// connected. When the connection has closed, the next <see cref="Exchange"/>
/// connects again and keeps trying for <see
/// cref="BluetoothTransportOptions.ConnectTimeout"/>.
/// </summary>
public sealed class BluetoothTransport : IMcuMgrTransport, IAsyncDisposable
{
    /// <summary>The length of the SMP header, whose bytes 2 and 3 give the length of the body.</summary>
    private const int HeaderLength = 8;

    /// <summary>The ATT payload of a connection whose MTU was never raised from the default of 23.</summary>
    private const int DefaultValueLength = 20;

    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AttemptDelay = TimeSpan.FromSeconds(1);

    private readonly Func<GattLink> _createLink;
    private readonly BluetoothTransportOptions _options;
    private readonly BehaviorSubject<bool> _connected = new(false);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private GattLink? _link;
    private int _valueLength = DefaultValueLength;
    private bool _disposed;

    internal BluetoothTransport(Func<GattLink> createLink, BluetoothTransportOptions options)
    {
        _createLink = createLink;
        _options = options;
    }

    public int MaxFrameLength => _options.MaxFrameLength ?? _valueLength;

    public IObservable<bool> Connected => _connected.DistinctUntilChanged();

    public async Task<byte[]> Exchange(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var link = await EnsureConnected(cancellationToken).ConfigureAwait(false);
            if (frame.Length > MaxFrameLength)
            {
                throw new McuMgrException($"The request is {frame.Length} bytes, and the connection carries {MaxFrameLength}.");
            }

            var reply = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var received = new MemoryStream();
            using var values = link.Values.Subscribe(value =>
            {
                lock (received)
                {
                    received.Write(value);
                    if (received.Length >= HeaderLength)
                    {
                        var buffer = received.GetBuffer();
                        var length = HeaderLength + BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2));
                        if (received.Length >= length)
                        {
                            reply.TrySetResult(buffer.AsSpan(0, length).ToArray());
                        }
                    }
                }
            });
            using var closed = link.Closed.Subscribe(_ => reply.TrySetException(new IOException("The connection closed before the device replied.")));

            // The time allowed covers the writes as well, because a platform
            // that has no room for a write may not report that the
            // connection has closed.
            using var allowed = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            allowed.CancelAfter(_options.ReplyTimeout);
            try
            {
                for (var offset = 0; offset < frame.Length; offset += _valueLength)
                {
                    await link.Write(frame.Slice(offset, Math.Min(_valueLength, frame.Length - offset)).ToArray(), allowed.Token).ConfigureAwait(false);
                }

                return await reply.Task.WaitAsync(allowed.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A reply that arrives late would be read as the reply to the
                // next request, so the connection is closed.
                await Drop(link).ConfigureAwait(false);
                throw new TimeoutException($"The device did not reply within {_options.ReplyTimeout.TotalSeconds:F0} s.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            if (_link is { } link)
            {
                await Drop(link).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        _connected.OnCompleted();
    }

    internal async Task Open(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnected(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<GattLink> EnsureConnected(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_link is { } open)
        {
            return open;
        }

        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(_options.ConnectTimeout);
        Exception? last = null;
        while (true)
        {
            var link = _createLink();
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(window.Token);
            attempt.CancelAfter(AttemptTimeout);
            try
            {
                await link.Connect(attempt.Token).ConfigureAwait(false);

                _link = link;
                _valueLength = Math.Max(DefaultValueLength, link.MaxValueLength);
                link.Closed.Subscribe(_ =>
                {
                    if (Interlocked.CompareExchange(ref _link, null, link) == link)
                    {
                        _connected.OnNext(false);

                        // A connection that closed by itself still holds the
                        // platform's objects, and Windows goes on raising
                        // their events. They are released on another thread,
                        // because this one is the platform's callback.
                        Task.Run(() => Release(link));
                    }
                });

                // The connection may have closed before the subscription.
                if (_link == link)
                {
                    _connected.OnNext(true);
                    return link;
                }

                last = new IOException("The connection closed as soon as it opened.");
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                last = ex is OperationCanceledException ? new TimeoutException("The device did not accept a connection.") : ex;
            }

            await link.DisposeAsync().ConfigureAwait(false);
            try
            {
                await Task.Delay(AttemptDelay, window.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"No connection to the device after {_options.ConnectTimeout.TotalSeconds:F0} s: {last?.Message}", last);
            }
        }
    }

    private static async Task Release(GattLink link)
    {
        try
        {
            await link.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The connection has closed already, and nothing waits for this.
        }
    }

    private async Task Drop(GattLink link)
    {
        if (Interlocked.CompareExchange(ref _link, null, link) == link)
        {
            _connected.OnNext(false);
        }

        await link.DisposeAsync().ConfigureAwait(false);
    }
}
