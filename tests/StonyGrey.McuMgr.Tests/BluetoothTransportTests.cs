// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;

using StonyGrey.McuMgr.Bluetooth;

namespace StonyGrey.McuMgr.Tests;

public class BluetoothTransportTests
{
    /// <summary>
    /// A connection whose device joins the values of a request, and answers
    /// with a frame of <see cref="ReplyBodyLength"/> body bytes in values of
    /// <see cref="MaxValueLength"/> bytes.
    /// </summary>
    private sealed class FakeLink(int maxValueLength) : GattLink
    {
        private readonly MemoryStream _request = new();

        public override int MaxValueLength => maxValueLength;

        public int ReplyBodyLength { get; init; } = 4;

        public bool Refuse { get; init; }

        public bool Silent { get; init; }

        public List<int> WrittenLengths { get; } = [];

        public bool Disposed { get; private set; }

        public override Task Connect(CancellationToken cancellationToken)
            => Refuse ? Task.FromException(new IOException("The device is not advertising.")) : Task.CompletedTask;

        public override Task Write(byte[] value, CancellationToken cancellationToken)
        {
            WrittenLengths.Add(value.Length);
            _request.Write(value);
            var request = _request.ToArray();
            if (!Silent && request.Length >= 8 && request.Length == 8 + BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(2)))
            {
                _request.SetLength(0);
                var reply = new byte[8 + ReplyBodyLength];
                request.AsSpan(0, 8).CopyTo(reply);
                BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2), (ushort)ReplyBodyLength);
                for (var i = 8; i < reply.Length; i++)
                {
                    reply[i] = (byte)i;
                }

                foreach (var value1 in reply.Chunk(maxValueLength))
                {
                    OnValue(value1);
                }
            }

            return Task.CompletedTask;
        }

        public void Close() => OnClosed();

        public override ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private static byte[] Frame(int bodyLength)
    {
        var frame = new byte[8 + bodyLength];
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), (ushort)bodyLength);
        return frame;
    }

    private static async Task<BluetoothTransport> Open(Func<GattLink> createLink, BluetoothTransportOptions? options = null)
    {
        var transport = new BluetoothTransport(createLink, options ?? new BluetoothTransportOptions());
        await transport.Open(CancellationToken.None);
        return transport;
    }

    [Fact]
    public async Task A_frame_is_at_most_one_value_unless_the_device_joins_values()
    {
        var link = new FakeLink(244);
        await using var transport = await Open(() => link);

        Assert.Equal(244, transport.MaxFrameLength);
        await transport.Exchange(Frame(236));
        Assert.Equal([244], link.WrittenLengths);
        await Assert.ThrowsAsync<McuMgrException>(() => transport.Exchange(Frame(237)));
    }

    [Fact]
    public async Task A_longer_frame_is_written_as_several_values()
    {
        var link = new FakeLink(244);
        await using var transport = await Open(() => link, new BluetoothTransportOptions { MaxFrameLength = 2475 });

        Assert.Equal(2475, transport.MaxFrameLength);
        await transport.Exchange(Frame(592));
        Assert.Equal([244, 244, 112], link.WrittenLengths);
    }

    [Fact]
    public async Task A_reply_is_joined_from_several_notifications()
    {
        var link = new FakeLink(20) { ReplyBodyLength = 100 };
        await using var transport = await Open(() => link);

        var reply = await transport.Exchange(Frame(4));

        Assert.Equal(108, reply.Length);
        Assert.Equal(107, reply[^1]);
    }

    [Fact]
    public async Task The_transport_connects_again_after_the_connection_closes()
    {
        var links = new List<FakeLink>();
        await using var transport = await Open(() =>
        {
            links.Add(new FakeLink(100));
            return links[^1];
        });
        var states = new List<bool>();
        using var subscription = transport.Connected.Subscribe(states.Add);

        links[0].Close();
        await transport.Exchange(Frame(4));

        Assert.Equal(2, links.Count);
        Assert.Equal([true, false, true], states);
        Assert.Equal([12], links[1].WrittenLengths);
    }

    [Fact]
    public async Task A_connection_that_closes_by_itself_is_disposed()
    {
        var links = new List<FakeLink>();
        await using var transport = await Open(() =>
        {
            links.Add(new FakeLink(100));
            return links[^1];
        });

        links[0].Close();
        for (var i = 0; i < 100 && !links[0].Disposed; i++)
        {
            await Task.Delay(20);
        }

        Assert.True(links[0].Disposed);
        await transport.Exchange(Frame(4));
        Assert.False(links[1].Disposed);
    }

    [Fact]
    public async Task A_refused_connection_is_tried_again_until_the_time_allowed_has_passed()
    {
        var attempts = 0;
        var options = new BluetoothTransportOptions { ConnectTimeout = TimeSpan.FromSeconds(2.5) };

        var error = await Assert.ThrowsAsync<TimeoutException>(() => Open(() =>
        {
            attempts++;
            return new FakeLink(100) { Refuse = true };
        }, options));

        Assert.InRange(attempts, 2, 3);
        Assert.Contains("not advertising", error.Message);
    }

    [Fact]
    public async Task A_reply_that_does_not_arrive_closes_the_connection()
    {
        var link = new FakeLink(100) { Silent = true };
        await using var transport = await Open(() => link, new BluetoothTransportOptions { ReplyTimeout = TimeSpan.FromMilliseconds(200) });

        await Assert.ThrowsAsync<TimeoutException>(() => transport.Exchange(Frame(4)));

        Assert.True(link.Disposed);
        Assert.False(await transport.Connected.FirstAsync().ToTask());
    }

    [Fact]
    public async Task An_exchange_fails_when_the_connection_closes_before_the_reply()
    {
        var link = new FakeLink(100) { Silent = true };
        await using var transport = await Open(() => link);

        var exchange = transport.Exchange(Frame(4));
        await Task.Delay(50);
        link.Close();

        await Assert.ThrowsAsync<IOException>(() => exchange);
    }
}
