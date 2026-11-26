// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Buffers.Binary;

namespace StonyGrey.McuMgr;

/// <summary>
/// The SMP frame: an 8-byte header and a CBOR map. The header holds the
/// operation and protocol version (byte 0), flags (1), body length (2-3, big
/// endian), group (4-5, big endian), sequence number (6), and command id (7).
/// </summary>
internal static class SmpFrame
{
    public const int HeaderLength = 8;

    public const int Read = 0;
    public const int ReadResponse = 1;
    public const int Write = 2;
    public const int WriteResponse = 3;

    public const int OsGroup = 0;
    public const int ImageGroup = 1;

    /// <summary>
    /// SMP version 2, which is the value 1 in bits 3 and 4 of byte 0. A device
    /// answers a version 2 request with an error's group and code. It answers
    /// a version 1 request with a general code only.
    /// </summary>
    private const int Version2 = 1 << 3;

    public static byte[] Encode(int operation, int group, byte sequence, int command, ReadOnlySpan<byte> body)
    {
        var frame = new byte[HeaderLength + body.Length];
        frame[0] = (byte)(operation | Version2);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), (ushort)body.Length);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)group);
        frame[6] = sequence;
        frame[7] = (byte)command;
        body.CopyTo(frame.AsSpan(HeaderLength));
        return frame;
    }

    /// <summary>Checks that <paramref name="frame"/> answers the given request, and returns its body.</summary>
    public static ReadOnlyMemory<byte> Decode(ReadOnlyMemory<byte> frame, int operation, int group, byte sequence, int command)
    {
        var span = frame.Span;
        if (span.Length < HeaderLength)
        {
            throw new McuMgrException($"The reply is {span.Length} bytes, which is shorter than an SMP header.");
        }

        var length = BinaryPrimitives.ReadUInt16BigEndian(span[2..]);
        if (span.Length < HeaderLength + length)
        {
            throw new McuMgrException($"The reply's header gives a body of {length} bytes, and {span.Length - HeaderLength} arrived.");
        }

        if ((span[0] & 0x07) != operation + 1
            || BinaryPrimitives.ReadUInt16BigEndian(span[4..]) != group
            || span[6] != sequence
            || span[7] != command)
        {
            throw new McuMgrException("The reply does not answer the request that was sent.");
        }

        return frame.Slice(HeaderLength, length);
    }
}
