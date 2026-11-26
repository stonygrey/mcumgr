// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace StonyGrey.McuMgr.Tests;

/// <summary>Builds a file with the layout of a signed MCUboot image: header, body, and a TLV area that holds a SHA-256.</summary>
internal static class TestImage
{
    public static byte[] Build(byte major, byte minor, ushort revision, int bodyLength = 5000, bool protectedArea = false)
    {
        var header = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x96f3b83d);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)bodyLength);
        header[20] = major;
        header[21] = minor;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(22), revision);

        var body = new byte[bodyLength];
        new Random(major * 65536 + minor * 256 + revision).NextBytes(body);

        var signed = header.Concat(body).ToArray();
        var hash = SHA256.HashData(signed);

        var file = new List<byte>(signed);
        if (protectedArea)
        {
            // One 4-byte entry of an unrelated type.
            file.AddRange([0x08, 0x69, 12, 0, 0x50, 0, 4, 0, 1, 0, 0, 0]);
        }

        file.AddRange([0x07, 0x69, (byte)(4 + 4 + hash.Length), 0, 0x10, 0, (byte)hash.Length, 0]);
        file.AddRange(hash);
        return [.. file];
    }
}
