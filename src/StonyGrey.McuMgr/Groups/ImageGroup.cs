// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Groups;

/// <summary>One image slot as the device's image list reports it.</summary>
public sealed record ImageSlot(int Image, int Slot, string Version, ReadOnlyMemory<byte> Hash, bool Active, bool Confirmed, bool Pending, bool Bootable, bool Permanent);

/// <summary>The size of one slot, and the image number an upload to it takes.</summary>
public sealed record SlotInformation(int Image, int Slot, long Size, int? UploadImage);

/// <summary>Group 1: the images in the device's slots, and the upload of a new one.</summary>
public sealed class ImageGroup
{
    private const int Group = 1;
    private readonly McuMgrClient _client;

    internal ImageGroup(McuMgrClient client)
    {
        _client = client;
    }

    public async Task<IReadOnlyList<ImageSlot>> List(CancellationToken cancellationToken = default)
        => Slots(await _client.Send(McuMgrOperation.Read, Group, 0, null, cancellationToken).ConfigureAwait(false));

    /// <summary>Marks the image with <paramref name="hash"/> to be started once, on trial, at the next reset.</summary>
    public async Task<IReadOnlyList<ImageSlot>> Test(ReadOnlyMemory<byte> hash, CancellationToken cancellationToken = default)
        => Slots(await _client.Send(McuMgrOperation.Write, Group, 0, new CborMapBuilder().Add("hash", hash).Add("confirm", false), cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Confirms an image, so that MCUboot keeps it at the next reset. With no
    /// hash the running image is confirmed. With the hash of an image in the
    /// other slot, that image is installed permanently at the next reset, with
    /// no trial.
    /// </summary>
    public async Task<IReadOnlyList<ImageSlot>> Confirm(ReadOnlyMemory<byte>? hash = null, CancellationToken cancellationToken = default)
        => Slots(await _client.Send(McuMgrOperation.Write, Group, 0, new CborMapBuilder().Add("hash", hash).Add("confirm", true), cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Sends the bytes of an image that start at <paramref name="offset"/>.
    /// The first request also gives the image's length and its SHA-256, which
    /// the device uses to continue an upload that was interrupted. Returns the
    /// offset the device expects next.
    /// </summary>
    public async Task<int> UploadChunk(ReadOnlyMemory<byte> chunk, int offset, int imageLength, ReadOnlyMemory<byte> imageSha256, int image = 0, CancellationToken cancellationToken = default)
    {
        var reply = await _client.Send(McuMgrOperation.Write, Group, 1, UploadRequest(chunk, offset, imageLength, imageSha256, image), cancellationToken).ConfigureAwait(false);
        return reply.Has("off") ? (int)reply.Number("off") : throw new McuMgrException("The upload reply gives no offset.");
    }

    /// <summary>The frame length an upload chunk adds to its data, for the largest request, which is the first.</summary>
    internal static int UploadOverhead(int imageLength, int image)
        => McuMgrClient.OverheadOf(sample => UploadRequest(sample, 0, imageLength, new byte[32], image));

    /// <summary>Erases a slot. With no slot given the device erases the one an upload would go to.</summary>
    public Task Erase(int? slot = null, CancellationToken cancellationToken = default)
        => _client.Send(McuMgrOperation.Write, Group, 5, new CborMapBuilder().Add("slot", slot), cancellationToken);

    public async Task<IReadOnlyList<SlotInformation>> ReadSlotInformation(CancellationToken cancellationToken = default)
    {
        var reply = await _client.Send(McuMgrOperation.Read, Group, 6, null, cancellationToken).ConfigureAwait(false);
        var slots = new List<SlotInformation>();
        foreach (var entry in reply.List("images"))
        {
            var image = McuMgrReply.Of(entry);
            foreach (var slotEntry in image.List("slots"))
            {
                var slot = McuMgrReply.Of(slotEntry);
                slots.Add(new SlotInformation((int)image.Number("image"), (int)slot.Number("slot"), slot.Number("size"), slot.Has("upload_image_id") ? (int)slot.Number("upload_image_id") : null));
            }
        }

        return slots;
    }

    private static CborMapBuilder UploadRequest(ReadOnlyMemory<byte> chunk, int offset, int imageLength, ReadOnlyMemory<byte> imageSha256, int image)
    {
        var request = new CborMapBuilder();
        if (offset == 0)
        {
            request.Add("image", image).Add("len", imageLength).Add("sha", imageSha256);
        }

        return request.Add("off", offset).Add("data", chunk);
    }

    private static IReadOnlyList<ImageSlot> Slots(McuMgrReply reply)
        => [.. reply.List("images").Select(entry =>
        {
            var s = McuMgrReply.Of(entry);
            return new ImageSlot((int)s.Number("image"), (int)s.Number("slot"), s.Text("version"), s.Bytes("hash"), s.Flag("active"), s.Flag("confirmed"), s.Flag("pending"), s.Flag("bootable"), s.Flag("permanent"));
        })];
}
