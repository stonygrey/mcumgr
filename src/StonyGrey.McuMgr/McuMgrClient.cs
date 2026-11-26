// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Formats.Cbor;

using StonyGrey.McuMgr.Groups;

namespace StonyGrey.McuMgr;

/// <summary>The two request operations of SMP. The device's reply has the operation one higher.</summary>
public enum McuMgrOperation
{
    Read = 0,
    Write = 2,
}

/// <summary>
/// An MCUmgr client: the SMP request and reply exchange, and the command
/// groups Zephyr's MCUmgr serves. One command runs at a time. A group the
/// device was built without answers with <see cref="McuMgrException"/>.
/// </summary>
public sealed class McuMgrClient
{
    private readonly IMcuMgrTransport _transport;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private byte _sequence;

    public McuMgrClient(IMcuMgrTransport transport)
    {
        _transport = transport;
        Os = new OsGroup(this);
        Image = new ImageGroup(this);
        Statistics = new StatisticsGroup(this);
        Settings = new SettingsGroup(this);
        FileSystem = new FileSystemGroup(this);
        Shell = new ShellGroup(this);
        Enumeration = new EnumerationGroup(this);
        Zephyr = new ZephyrGroup(this);
    }

    /// <summary>The longest frame the transport carries in either direction.</summary>
    public int MaxFrameLength => _transport.MaxFrameLength;

    public OsGroup Os { get; }

    public ImageGroup Image { get; }

    public StatisticsGroup Statistics { get; }

    public SettingsGroup Settings { get; }

    public FileSystemGroup FileSystem { get; }

    public ShellGroup Shell { get; }

    public EnumerationGroup Enumeration { get; }

    public ZephyrGroup Zephyr { get; }

    /// <summary>
    /// Sends one command and returns the fields of the reply. An error in the
    /// reply becomes a <see cref="McuMgrException"/>. A group that is not one
    /// of the properties above, such as a vendor's own, is reached with this
    /// method.
    /// </summary>
    public async Task<McuMgrReply> Send(McuMgrOperation operation, int group, int command, CborMapBuilder? request = null, CancellationToken cancellationToken = default)
    {
        var body = (request ?? new CborMapBuilder()).Encode();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var sequence = _sequence++;
            var frame = SmpFrame.Encode((int)operation, group, sequence, command, body);
            if (frame.Length > _transport.MaxFrameLength)
            {
                throw new McuMgrException($"The request is {frame.Length} bytes, and the transport carries {_transport.MaxFrameLength}.");
            }

            var frameReply = await _transport.Exchange(frame, cancellationToken).ConfigureAwait(false);
            // MCUmgr writes maps of indefinite length, which the strict modes refuse.
            var reader = new CborReader(SmpFrame.Decode(frameReply, (int)operation, group, sequence, command), CborConformanceMode.Lax);
            var reply = McuMgrReply.Of(CborValue.Read(reader));

            // A version 2 reply names the group that defines the error. A
            // reply to a request that succeeded may carry rc 0.
            if (reply.Has("err"))
            {
                var error = McuMgrReply.Of(reply.Fields["err"]);
                throw new McuMgrException((int)error.Number("group"), (int)error.Number("rc"));
            }

            if (reply.Number("rc") != 0)
            {
                throw new McuMgrException(null, (int)reply.Number("rc"));
            }

            return reply;
        }
        catch (Exception ex) when (ex is CborContentException or InvalidOperationException or OverflowException)
        {
            throw new McuMgrException($"The reply's CBOR body could not be read: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The frame length a request adds to the bytes of its largest byte string
    /// field. An upload uses it to size a chunk so that the frame fits.
    /// </summary>
    internal static int OverheadOf(Func<byte[], CborMapBuilder> request)
    {
        // CBOR writes the length of a byte string of 256 bytes or more in
        // three bytes, and of a shorter one in fewer.
        const int sample = 256;
        return request(new byte[sample]).Encode().Length - sample + SmpFrame.HeaderLength;
    }
}
