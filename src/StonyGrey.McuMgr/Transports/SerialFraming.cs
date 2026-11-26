// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Text;

namespace StonyGrey.McuMgr.Transports;

/// <summary>
/// The SMP framing for a serial console. A packet is the frame with its length
/// before it and a CRC16 after it. The packet is cut into pieces, and each
/// piece is sent as one line: a two-byte marker, the piece in Base64, and a
/// newline. The first line's marker is 0x06 0x09 and the others' is
/// 0x04 0x14. A line is at most 127 bytes, so that it fits a console's line
/// buffer.
/// </summary>
public static class SerialFraming
{
    private const int MaxLineLength = 127;

    /// <summary>The most packet bytes one line carries: 124 Base64 characters decode to 93 bytes.</summary>
    private const int PieceLength = (MaxLineLength - 3) / 4 * 3;

    private static readonly byte[] FirstMarker = [0x06, 0x09];
    private static readonly byte[] NextMarker = [0x04, 0x14];

    /// <summary>The lines that carry <paramref name="frame"/>, each ending in a newline.</summary>
    public static IReadOnlyList<byte[]> Encode(ReadOnlySpan<byte> frame)
    {
        var packet = new byte[2 + frame.Length + 2];
        BinaryPrimitives.WriteUInt16BigEndian(packet, (ushort)(frame.Length + 2));
        frame.CopyTo(packet.AsSpan(2));
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2 + frame.Length), Crc16(frame));

        var lines = new List<byte[]>();
        for (var offset = 0; offset < packet.Length; offset += PieceLength)
        {
            var piece = packet.AsSpan(offset, Math.Min(PieceLength, packet.Length - offset));
            var text = Encoding.ASCII.GetBytes(Convert.ToBase64String(piece));
            lines.Add([.. offset == 0 ? FirstMarker : NextMarker, .. text, (byte)'\n']);
        }

        return lines;
    }

    /// <summary>CRC16 with polynomial 0x1021 and a start value of zero, the XMODEM form.</summary>
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (var value in data)
        {
            crc ^= (ushort)(value << 8);
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
        }

        return crc;
    }

    /// <summary>
    /// Puts received lines back together. A console also carries the device's
    /// log and shell text, so a line without a marker is ignored.
    /// </summary>
    public sealed class Decoder
    {
        private readonly MemoryStream _packet = new();

        /// <summary>
        /// Takes one line without its newline. Returns the frame when the line
        /// completes a packet, and null otherwise.
        /// </summary>
        public byte[]? Add(ReadOnlySpan<byte> line)
        {
            if (line.Length > 0 && line[^1] == '\r')
            {
                line = line[..^1];
            }

            if (line.StartsWith(FirstMarker))
            {
                _packet.SetLength(0);
            }
            else if (!line.StartsWith(NextMarker) || _packet.Length == 0)
            {
                return null;
            }

            try
            {
                _packet.Write(Convert.FromBase64String(Encoding.ASCII.GetString(line[2..])));
            }
            catch (FormatException)
            {
                _packet.SetLength(0);
                return null;
            }

            var bytes = _packet.GetBuffer().AsSpan(0, (int)_packet.Length);
            if (bytes.Length < 2)
            {
                return null;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes);
            if (bytes.Length < 2 + length)
            {
                return null;
            }

            _packet.SetLength(0);
            if (length < 2)
            {
                return null;
            }

            var frame = bytes.Slice(2, length - 2);
            return BinaryPrimitives.ReadUInt16BigEndian(bytes[length..]) == Crc16(frame) ? frame.ToArray() : null;
        }
    }
}
