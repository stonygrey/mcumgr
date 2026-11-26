// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Groups;

/// <summary>A hash or checksum of a file. The device reports a checksum as a number and a hash as bytes.</summary>
public sealed record FileHash(string Type, long Offset, long Length, long? Checksum, ReadOnlyMemory<byte> Hash);

/// <summary>A hash or checksum type the device supports. <see cref="IsHash"/> is false for a checksum.</summary>
public sealed record FileHashType(string Name, bool IsHash, int Size);

/// <summary>Group 8: the files of the device's file system.</summary>
public sealed class FileSystemGroup
{
    private const int Group = 8;
    private readonly McuMgrClient _client;

    internal FileSystemGroup(McuMgrClient client)
    {
        _client = client;
    }

    /// <summary>
    /// Reads a whole file. The device returns it in pieces, and the first
    /// piece gives the file's length. <paramref name="progress"/> receives the
    /// number of bytes read so far.
    /// </summary>
    public async Task<byte[]> Download(string name, IProgress<long>? progress = null, CancellationToken cancellationToken = default)
    {
        var content = new MemoryStream();
        long length = -1;
        do
        {
            var reply = await _client.Send(McuMgrOperation.Read, Group, 0, new CborMapBuilder().Add("off", content.Length).Add("name", name), cancellationToken).ConfigureAwait(false);
            if (reply.Has("len"))
            {
                length = reply.Number("len");
            }

            var data = reply.Bytes("data");
            if (reply.Number("off") != content.Length)
            {
                throw new McuMgrException("The device returned a piece of the file at another offset.");
            }

            content.Write(data);
            progress?.Report(content.Length);

            // A piece with no data ends a file whose length was not given.
            if (data.Length == 0)
            {
                break;
            }
        }
        while (length < 0 || content.Length < length);

        return content.ToArray();
    }

    /// <summary>
    /// Writes a whole file, replacing one of the same name. The chunks are
    /// sized to the transport's frame length and to <paramref name="bufferSize"/>,
    /// which is the device's MCUmgr buffer size when it is known.
    /// </summary>
    public async Task Upload(string name, ReadOnlyMemory<byte> content, int? bufferSize = null, IProgress<long>? progress = null, CancellationToken cancellationToken = default)
    {
        var frameLength = Math.Min(_client.MaxFrameLength, bufferSize ?? int.MaxValue);
        var chunkLength = frameLength - McuMgrClient.OverheadOf(sample => UploadRequest(name, sample, 0, content.Length));
        if (chunkLength <= 0)
        {
            throw new McuMgrException($"A frame of {frameLength} bytes cannot carry a piece of this file.");
        }

        var offset = 0;
        do
        {
            var chunk = content.Slice(offset, Math.Min(chunkLength, content.Length - offset));
            var reply = await _client.Send(McuMgrOperation.Write, Group, 0, UploadRequest(name, chunk, offset, content.Length), cancellationToken).ConfigureAwait(false);
            offset = (int)reply.Number("off", offset + chunk.Length);
            progress?.Report(offset);
        }
        while (offset < content.Length);
    }

    /// <summary>The length of a file in bytes.</summary>
    public async Task<long> ReadLength(string name, CancellationToken cancellationToken = default)
        => (await _client.Send(McuMgrOperation.Read, Group, 1, new CborMapBuilder().Add("name", name), cancellationToken).ConfigureAwait(false)).Number("len");

    /// <summary>
    /// A hash or checksum of a file, or of part of it. With no type the device
    /// uses its default, which is CRC32 when it supports it.
    /// </summary>
    public async Task<FileHash> ReadHash(string name, string? type = null, long? offset = null, long? length = null, CancellationToken cancellationToken = default)
    {
        var reply = await _client.Send(McuMgrOperation.Read, Group, 2, new CborMapBuilder().Add("name", name).Add("type", type).Add("off", offset).Add("len", length), cancellationToken).ConfigureAwait(false);
        return new FileHash(reply.Text("type"), reply.Number("off"), reply.Number("len"), reply.Fields.GetValueOrDefault("output") as long?, reply.Bytes("output"));
    }

    public async Task<IReadOnlyList<FileHashType>> ReadHashTypes(CancellationToken cancellationToken = default)
        => [.. (await _client.Send(McuMgrOperation.Read, Group, 3, null, cancellationToken).ConfigureAwait(false)).Map("types").Select(type =>
        {
            var t = McuMgrReply.Of(type.Value);
            return new FileHashType(type.Key, t.Number("format") == 1, (int)t.Number("size"));
        })];

    /// <summary>Closes the file the device holds open between the pieces of a transfer.</summary>
    public Task Close(CancellationToken cancellationToken = default)
        => _client.Send(McuMgrOperation.Write, Group, 4, null, cancellationToken);

    private static CborMapBuilder UploadRequest(string name, ReadOnlyMemory<byte> chunk, int offset, int length)
        => new CborMapBuilder().Add("off", offset).Add("data", chunk).Add("name", name).Add("len", offset == 0 ? length : null);
}
