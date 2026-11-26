// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Buffers.Binary;

namespace StonyGrey.McuMgr;

/// <summary>
/// A signed MCUboot image file. The version is read from the image header,
/// and the hash from the TLV area that follows the image. MCUmgr names an
/// image by that hash in its list, test, and confirm commands.
/// </summary>
public sealed class McuMgrImage
{
    private const uint HeaderMagic = 0x96f3b83d;
    private const int HeaderLength = 32;
    private const ushort TlvMagic = 0x6907;
    private const ushort ProtectedTlvMagic = 0x6908;
    private const ushort Sha256 = 0x10;
    private const ushort Sha384 = 0x11;
    private const ushort Sha512 = 0x12;

    private McuMgrImage(byte[] data, string version, byte[] hash)
    {
        Data = data;
        Version = version;
        Hash = hash;
    }

    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>The version as MCUmgr prints it: major, minor, and revision, with the build number when it is not zero.</summary>
    public string Version { get; }

    public ReadOnlyMemory<byte> Hash { get; }

    /// <summary>Parses a signed image. Throws <see cref="FormatException"/> for any other file.</summary>
    public static McuMgrImage Parse(byte[] data)
    {
        var span = data.AsSpan();
        if (span.Length < HeaderLength || BinaryPrimitives.ReadUInt32LittleEndian(span) != HeaderMagic)
        {
            throw new FormatException("The file does not start with an MCUboot image header.");
        }

        var headerSize = BinaryPrimitives.ReadUInt16LittleEndian(span[8..]);
        var imageSize = BinaryPrimitives.ReadUInt32LittleEndian(span[12..]);
        var build = BinaryPrimitives.ReadUInt32LittleEndian(span[24..]);
        var version = $"{span[20]}.{span[21]}.{BinaryPrimitives.ReadUInt16LittleEndian(span[22..])}";
        if (build != 0)
        {
            version += $".{build}";
        }

        // The TLV area follows the image: an optional protected area and then
        // the unprotected area that holds the hash and the signature. Each
        // area starts with a magic number and its own total length.
        long offset = headerSize + (long)imageSize;
        if (TryReadArea(span, offset, ProtectedTlvMagic, out var protectedLength))
        {
            offset += protectedLength;
        }

        if (!TryReadArea(span, offset, TlvMagic, out var length))
        {
            throw new FormatException("The file has no MCUboot TLV area, so it is not a signed image.");
        }

        var end = offset + length;
        offset += 4;
        while (offset + 4 <= end)
        {
            var type = BinaryPrimitives.ReadUInt16LittleEndian(span[(int)offset..]);
            var entryLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(int)(offset + 2)..]);
            offset += 4;
            if (offset + entryLength > end)
            {
                break;
            }

            if (type is Sha256 or Sha384 or Sha512)
            {
                return new McuMgrImage(data, version, span.Slice((int)offset, entryLength).ToArray());
            }

            offset += entryLength;
        }

        throw new FormatException("The image's TLV area holds no hash.");
    }

    private static bool TryReadArea(ReadOnlySpan<byte> span, long offset, ushort magic, out ushort length)
    {
        length = 0;
        if (offset + 4 > span.Length || BinaryPrimitives.ReadUInt16LittleEndian(span[(int)offset..]) != magic)
        {
            return false;
        }

        length = BinaryPrimitives.ReadUInt16LittleEndian(span[(int)(offset + 2)..]);
        return length >= 4 && offset + length <= span.Length;
    }
}
