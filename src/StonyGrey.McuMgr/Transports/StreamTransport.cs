// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive.Linq;

namespace StonyGrey.McuMgr.Transports;

/// <summary>
/// MCUmgr over a serial console, through any <see cref="Stream"/>: a serial
/// port's stream, a pipe, or a socket's. The stream is the caller's, so this
/// class does not open it or close it, and reports the connection as always
/// open.
///
/// <paramref name="maxFrameLength"/> is the device's MCUmgr buffer size. A
/// device built with the defaults has 384 bytes.
/// </summary>
public sealed class StreamTransport(Stream stream, int maxFrameLength = 256) : IMcuMgrTransport
{
    /// <summary>How long a reply may take. Erasing flash for the first chunk of an upload is the slowest request.</summary>
    public TimeSpan ReplyTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public int MaxFrameLength => maxFrameLength;

    public IObservable<bool> Connected => Observable.Return(true).Concat(Observable.Never<bool>());

    public async Task<byte[]> Exchange(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        foreach (var line in SerialFraming.Encode(frame.Span))
        {
            await stream.WriteAsync(line, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReplyTimeout);

        var decoder = new SerialFraming.Decoder();
        var line1 = new MemoryStream();
        var buffer = new byte[256];
        try
        {
            while (true)
            {
                // A serial port's stream on macOS and Linux does not end a
                // read when its token is cancelled, so the wait is ended here.
                var read = await stream.ReadAsync(buffer, timeout.Token).AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new IOException("The stream closed before the device replied.");
                }

                foreach (var value in buffer.AsSpan(0, read))
                {
                    if (value != '\n')
                    {
                        line1.WriteByte(value);
                        continue;
                    }

                    var reply = decoder.Add(line1.GetBuffer().AsSpan(0, (int)line1.Length));
                    line1.SetLength(0);
                    if (reply is not null)
                    {
                        return reply;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The device did not reply within {ReplyTimeout.TotalSeconds:F0} s.");
        }
    }
}
