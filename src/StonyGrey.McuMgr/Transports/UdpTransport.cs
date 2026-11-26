// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Sockets;
using System.Reactive.Linq;

namespace StonyGrey.McuMgr.Transports;

/// <summary>
/// MCUmgr over UDP: each frame is one datagram to the device's MCUmgr port,
/// 1337 by default, and the reply is one datagram back. UDP has no
/// connection, so this class reports the connection as always open.
///
/// <paramref name="maxFrameLength"/> is the device's MCUmgr buffer size. The
/// UDP transport's default on a device is 2048 bytes.
/// </summary>
public sealed class UdpTransport(IPEndPoint device, int maxFrameLength = 1024) : IMcuMgrTransport, IDisposable
{
    public const int DefaultPort = 1337;

    private readonly UdpClient _socket = new(device.AddressFamily);

    /// <summary>How long a reply may take. Erasing flash for the first chunk of an upload is the slowest request.</summary>
    public TimeSpan ReplyTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public int MaxFrameLength => maxFrameLength;

    public IObservable<bool> Connected => Observable.Return(true).Concat(Observable.Never<bool>());

    public async Task<byte[]> Exchange(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        await _socket.SendAsync(frame, device, cancellationToken).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReplyTimeout);
        try
        {
            while (true)
            {
                var reply = await _socket.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                // A datagram from another sender is not the device's reply.
                if (reply.RemoteEndPoint.Equals(device))
                {
                    return reply.Buffer;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The device did not reply within {ReplyTimeout.TotalSeconds:F0} s.");
        }
    }

    public void Dispose() => _socket.Dispose();
}
