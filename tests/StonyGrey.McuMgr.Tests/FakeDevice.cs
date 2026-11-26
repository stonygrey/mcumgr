// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Reactive.Subjects;

namespace StonyGrey.McuMgr.Tests;

/// <summary>
/// A device that answers MCUmgr commands as Zephyr's MCUmgr and MCUboot do.
/// Each of its images has two slots: an upload goes to the second slot, a
/// test mark makes the next reset exchange the slots, an image that is not
/// newer than the running one is refused, and an image that is reset before
/// it is confirmed is exchanged back. A device has one image unless the
/// constructor is given a second, as an nRF5340 has for its network core.
/// </summary>
internal sealed class FakeDevice : IMcuMgrTransport
{
    private readonly BehaviorSubject<bool> _connected = new(false);
    private readonly SortedDictionary<int, Slots> _images = [];
    private int _uploadImage;
    private byte[] _upload = [];
    private int _uploadLength;
    private byte[] _uploadSha = [];

    public FakeDevice(byte[] runningImage, byte[]? secondRunningImage = null)
    {
        _images[0] = new Slots(McuMgrImage.Parse(runningImage));
        if (secondRunningImage is not null)
        {
            _images[1] = new Slots(McuMgrImage.Parse(secondRunningImage));
        }
    }

    /// <summary>The two slots of one image.</summary>
    private sealed class Slots(McuMgrImage primary)
    {
        public McuMgrImage Primary = primary;
        public bool PrimaryConfirmed = true;
        public McuMgrImage? Secondary;
        public bool SecondaryPending;
        public bool RevertAtReset;
    }

    public int MaxFrameLength { get; init; } = 512;

    public int BufferSize { get; init; } = 2048;

    public IObservable<bool> Connected => _connected;

    /// <summary>When true, the device refuses an upload whose version is not higher than the running image's.</summary>
    public bool RefuseOldUploads { get; init; } = true;

    /// <summary>The transport fails this many exchanges from now.</summary>
    public int FailNextExchanges { get; set; }

    /// <summary>The transport fails this many exchanges after each reset, as it does while MCUboot exchanges the slots.</summary>
    public int FailExchangesAfterReset { get; init; }

    /// <summary>
    /// When true, the image list leaves out the running slot of image 1, as
    /// Zephyr does for a slot it cannot read.
    /// </summary>
    public bool SecondImageRunningSlotUnread { get; init; }

    /// <summary>
    /// When true, the device answers as one built for MCUboot's direct XIP
    /// mode: it has no image state write, and a reset starts the image with
    /// the higher version. The image list gives the running image as slot 0.
    /// </summary>
    public bool DirectXip { get; init; }

    /// <summary>The offsets of the upload chunks the device accepted.</summary>
    public List<int> AcceptedOffsets { get; } = [];

    public int Resets { get; private set; }

    public string RunningVersion => VersionOf(0);

    public bool RunningConfirmed => ConfirmedOf(0);

    public string VersionOf(int image) => _images[image].Primary.Version;

    public bool ConfirmedOf(int image) => _images[image].PrimaryConfirmed;

    /// <summary>The image numbers of the uploads the device accepted, one entry for each chunk.</summary>
    public List<int> AcceptedImages { get; } = [];

    /// <summary>
    /// How long after its reply to the reset command the device resets. A
    /// real device waits 250 ms, so that the reply is sent first. Until then
    /// it answers commands with the image it was running.
    /// </summary>
    public TimeSpan ResetDelay { get; init; }

    /// <summary>Closes the connection, as a device that goes out of range does.</summary>
    public void Disconnect() => _connected.OnNext(false);

    /// <summary>Resets the device as a power cycle does.</summary>
    public void Reset()
    {
        Resets++;
        FailNextExchanges = FailExchangesAfterReset;
        foreach (var image in _images.Values)
        {
            if (DirectXip)
            {
                if (image.Secondary is not null && Newer(image.Secondary, image.Primary))
                {
                    (image.Primary, image.Secondary) = (image.Secondary, image.Primary);
                }
            }
            else if (image.SecondaryPending && image.Secondary is not null && Newer(image.Secondary, image.Primary))
            {
                (image.Primary, image.Secondary) = (image.Secondary, image.Primary);
                image.PrimaryConfirmed = false;
                image.RevertAtReset = true;
            }
            else if (image.RevertAtReset && !image.PrimaryConfirmed && image.Secondary is not null)
            {
                (image.Primary, image.Secondary) = (image.Secondary, image.Primary);
                image.PrimaryConfirmed = true;
                image.RevertAtReset = false;
            }

            image.SecondaryPending = false;
        }

        // The closure is published after the slots are exchanged, because a
        // subscriber sends its next command as soon as it is told.
        _connected.OnNext(false);
    }

    public async Task<byte[]> Exchange(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        // A real transport completes later, on another thread.
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();

        if (FailNextExchanges > 0)
        {
            FailNextExchanges--;
            _connected.OnNext(false);
            throw new IOException("The connection closed.");
        }

        if (!_connected.Value)
        {
            _connected.OnNext(true);
        }

        var operation = frame.Span[0] & 0x07;
        var version = frame.Span[0] & 0x18;
        var sequence = frame.Span[6];
        var group = BinaryPrimitives.ReadUInt16BigEndian(frame.Span[4..]);
        var command = frame.Span[7];
        var reader = new CborReader(frame[8..], CborConformanceMode.Lax);
        var writer = new CborWriter(CborConformanceMode.Lax);
        writer.WriteStartMap(null);
        var resetAfter = false;

        switch (group, command, operation)
        {
            case (0, 0, 2):
                reader.ReadStartMap();
                reader.ReadTextString();
                writer.WriteTextString("r");
                writer.WriteTextString(reader.ReadTextString());
                break;
            case (0, 5, 2):
                resetAfter = true;
                break;
            case (0, 6, 0):
                writer.WriteTextString("buf_size");
                writer.WriteInt32(BufferSize);
                writer.WriteTextString("buf_count");
                writer.WriteInt32(2);
                break;
            case (1, 0, 0):
                WriteSlots(writer);
                break;
            case (1, 0, 2) when DirectXip:
                writer.WriteTextString("rc");
                writer.WriteInt32(8);
                break;
            case (1, 0, 2):
                SetState(reader);
                WriteSlots(writer);
                break;
            case (1, 1, 2):
                Upload(reader, writer);
                break;
            case (0, 2, 0):
                writer.WriteTextString("tasks");
                writer.WriteStartMap(null);
                writer.WriteTextString("main");
                writer.WriteStartMap(null);
                WriteNumbers(writer, ("prio", 0), ("tid", 1), ("state", 2), ("stkuse", 512), ("stksiz", 2048), ("cswcnt", 7), ("runtime", 99));
                writer.WriteEndMap();
                writer.WriteEndMap();
                break;
            case (0, 3, 0):
                writer.WriteTextString("tasks");
                writer.WriteStartMap(null);
                writer.WriteTextString("0");
                writer.WriteStartMap(null);
                WriteNumbers(writer, ("nblks", 4096), ("nfree", 3000), ("min", 2500));
                writer.WriteEndMap();
                writer.WriteEndMap();
                break;
            case (0, 4, 0):
                writer.WriteTextString("datetime");
                writer.WriteTextString(DateTimeText);
                break;
            case (0, 4, 2):
                DateTimeText = Fields(reader)["datetime"] as string ?? string.Empty;
                break;
            case (0, 7, 0):
                writer.WriteTextString("output");
                writer.WriteTextString(Fields(reader).GetValueOrDefault("format") as string == "a" ? "Zephyr fake 4.2.0" : "Zephyr");
                break;
            case (0, 8, 0):
                if (Fields(reader).GetValueOrDefault("query") as string == "mode")
                {
                    WriteNumbers(writer, ("mode", 3));
                    writer.WriteTextString("no-downgrade");
                    writer.WriteBoolean(true);
                }
                else
                {
                    writer.WriteTextString("bootloader");
                    writer.WriteTextString("MCUboot");
                }

                break;
            case (2, 1, 0):
                writer.WriteTextString("stat_list");
                writer.WriteStartArray(null);
                writer.WriteTextString("smp_svr_stats");
                writer.WriteEndArray();
                break;
            case (2, 0, 0):
                if (Fields(reader)["name"] as string != "smp_svr_stats")
                {
                    WriteGroupError(writer, 2, 3);
                    break;
                }

                writer.WriteTextString("name");
                writer.WriteTextString("smp_svr_stats");
                writer.WriteTextString("fields");
                writer.WriteStartMap(null);
                WriteNumbers(writer, ("ticks", 1234), ("errors", 0));
                writer.WriteEndMap();
                break;
            case (3, 0, 0):
            {
                var request = Fields(reader);
                if (!Settings.TryGetValue((string)request["name"]!, out var value))
                {
                    WriteGroupError(writer, 3, 5);
                    break;
                }

                var limit = request.GetValueOrDefault("max_size") is long max ? (int)max : value.Length;
                writer.WriteTextString("val");
                writer.WriteByteString(value.AsSpan(0, Math.Min(limit, value.Length)));
                break;
            }

            case (3, 0, 2):
            {
                var request = Fields(reader);
                Settings[(string)request["name"]!] = (byte[])request["val"]!;
                break;
            }

            case (3, 1, 2):
                Settings.Remove((string)Fields(reader)["name"]!);
                break;
            case (3, 2, 2):
                Commits++;
                break;
            case (3, 3, 0):
                Loads++;
                break;
            case (3, 3, 2):
                Saves++;
                break;
            case (8, 0, 0):
            {
                var request = Fields(reader);
                if (!Files.TryGetValue((string)request["name"]!, out var file))
                {
                    WriteGroupError(writer, 8, 5);
                    break;
                }

                var offset = (int)(long)request["off"]!;
                var piece = file.AsSpan(offset, Math.Min(FilePieceLength, file.Length - offset));
                WriteNumbers(writer, ("off", offset));
                writer.WriteTextString("data");
                writer.WriteByteString(piece);
                if (offset == 0)
                {
                    WriteNumbers(writer, ("len", file.Length));
                }

                break;
            }

            case (8, 0, 2):
            {
                var request = Fields(reader);
                var name = (string)request["name"]!;
                var offset = (int)(long)request["off"]!;
                var existing = offset == 0 ? [] : Files[name];
                Files[name] = [.. existing.AsSpan(0, offset), .. (byte[])request["data"]!];
                WriteNumbers(writer, ("off", Files[name].Length));
                break;
            }

            case (8, 1, 0):
                if (!Files.TryGetValue((string)Fields(reader)["name"]!, out var sized))
                {
                    WriteGroupError(writer, 8, 5);
                    break;
                }

                WriteNumbers(writer, ("len", sized.Length));
                break;
            case (8, 2, 0):
            {
                var request = Fields(reader);
                var content = Files[(string)request["name"]!];
                var type = request.GetValueOrDefault("type") as string ?? "crc32";
                writer.WriteTextString("type");
                writer.WriteTextString(type);
                WriteNumbers(writer, ("len", content.Length));
                writer.WriteTextString("output");
                if (type == "sha256")
                {
                    writer.WriteByteString(System.Security.Cryptography.SHA256.HashData(content));
                }
                else
                {
                    writer.WriteUInt32(System.IO.Hashing.Crc32.HashToUInt32(content));
                }

                break;
            }

            case (8, 3, 0):
                writer.WriteTextString("types");
                writer.WriteStartMap(null);
                writer.WriteTextString("crc32");
                writer.WriteStartMap(null);
                WriteNumbers(writer, ("format", 0), ("size", 4));
                writer.WriteEndMap();
                writer.WriteTextString("sha256");
                writer.WriteStartMap(null);
                WriteNumbers(writer, ("format", 1), ("size", 32));
                writer.WriteEndMap();
                writer.WriteEndMap();
                break;
            case (8, 4, 2):
                FileCloses++;
                break;
            case (9, 0, 2):
            {
                var words = ((List<object?>)Fields(reader)["argv"]!).Cast<string>().ToArray();
                writer.WriteTextString("o");
                writer.WriteTextString(string.Join(' ', words) + " ran");
                WriteNumbers(writer, ("ret", words[0] == "fail" ? -22 : 0));
                break;
            }

            case (10, 0, 0):
                WriteNumbers(writer, ("count", ServedGroups.Length));
                break;
            case (10, 1, 0):
                writer.WriteTextString("groups");
                writer.WriteStartArray(null);
                foreach (var served in ServedGroups)
                {
                    writer.WriteInt32(served.Id);
                }

                writer.WriteEndArray();
                break;
            case (10, 3, 0):
            {
                var wanted = (Fields(reader).GetValueOrDefault("groups") as List<object?>)?.Cast<long>().ToHashSet();
                writer.WriteTextString("groups");
                writer.WriteStartArray(null);
                foreach (var served in ServedGroups.Where(g => wanted is null || wanted.Contains(g.Id)))
                {
                    writer.WriteStartMap(null);
                    WriteNumbers(writer, ("group", served.Id));
                    writer.WriteTextString("name");
                    writer.WriteTextString(served.Name);
                    WriteNumbers(writer, ("handlers", served.Handlers));
                    writer.WriteEndMap();
                }

                writer.WriteEndArray();
                break;
            }

            case (63, 0, 2):
                StorageErases++;
                Settings.Clear();
                break;
            default:
                writer.WriteTextString("rc");
                writer.WriteInt32(8);
                break;
        }

        writer.WriteEndMap();
        var body = writer.Encode();
        var reply = new byte[8 + body.Length];
        reply[0] = (byte)((operation + 1) | version);
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2), (ushort)body.Length);
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(4), group);
        reply[6] = sequence;
        reply[7] = command;
        body.CopyTo(reply, 8);

        if (resetAfter && ResetDelay > TimeSpan.Zero)
        {
            _ = Task.Delay(ResetDelay, CancellationToken.None).ContinueWith(_ => Reset(), TaskScheduler.Default);
        }
        else if (resetAfter)
        {
            Reset();
        }

        return reply;
    }

    private static readonly (int Id, string Name, int Handlers)[] ServedGroups =
        [(0, "os mgmt", 9), (1, "img mgmt", 7), (2, "stat mgmt", 2), (3, "settings mgmt", 4), (8, "fs mgmt", 5), (9, "shell mgmt", 1), (10, "enum mgmt", 4), (63, "zephyr basic", 1)];

    public Dictionary<string, byte[]> Settings { get; } = [];

    public Dictionary<string, byte[]> Files { get; } = [];

    /// <summary>The most file bytes the device returns in one download reply.</summary>
    public int FilePieceLength { get; init; } = 100;

    public string DateTimeText { get; private set; } = "2026-11-24T08:00:00";

    public int Commits { get; private set; }

    public int Loads { get; private set; }

    public int Saves { get; private set; }

    public int FileCloses { get; private set; }

    public int StorageErases { get; private set; }

    private static Dictionary<string, object?> Fields(CborReader reader)
        => CborValue.Read(reader) as Dictionary<string, object?> ?? [];

    private static void WriteNumbers(CborWriter writer, params (string Key, long Value)[] fields)
    {
        foreach (var (key, value) in fields)
        {
            writer.WriteTextString(key);
            writer.WriteInt64(value);
        }
    }

    private static void WriteGroupError(CborWriter writer, int group, int code)
    {
        writer.WriteTextString("err");
        writer.WriteStartMap(2);
        WriteNumbers(writer, ("group", group), ("rc", code));
        writer.WriteEndMap();
    }

    private void SetState(CborReader reader)
    {
        byte[]? hash = null;
        var confirm = false;
        reader.ReadStartMap();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            switch (reader.ReadTextString())
            {
                case "hash":
                    hash = reader.ReadByteString();
                    break;
                case "confirm":
                    confirm = reader.ReadBoolean();
                    break;
                default:
                    reader.SkipValue();
                    break;
            }
        }

        // A confirm with no hash applies to the running image of image 0.
        if (hash is null)
        {
            if (confirm)
            {
                _images[0].PrimaryConfirmed = true;
                _images[0].RevertAtReset = false;
            }

            return;
        }

        foreach (var image in _images.Values)
        {
            if (confirm && image.Primary.Hash.Span.SequenceEqual(hash))
            {
                image.PrimaryConfirmed = true;
                image.RevertAtReset = false;
            }
            else if (image.Secondary is not null && image.Secondary.Hash.Span.SequenceEqual(hash))
            {
                image.SecondaryPending = true;
            }
        }
    }

    private void Upload(CborReader reader, CborWriter writer)
    {
        var offset = 0;
        var number = 0;
        byte[] data = [];
        reader.ReadStartMap();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            switch (reader.ReadTextString())
            {
                case "off":
                    offset = (int)reader.ReadUInt32();
                    break;
                case "image":
                    number = (int)reader.ReadUInt32();
                    break;
                case "data":
                    data = reader.ReadByteString();
                    break;
                case "len":
                    if (offset == 0)
                    {
                        _uploadLength = (int)reader.ReadUInt32();
                    }
                    else
                    {
                        reader.SkipValue();
                    }

                    break;
                case "sha":
                    var sha = reader.ReadByteString();
                    // The same image again: the upload continues where it stopped.
                    if (!sha.AsSpan().SequenceEqual(_uploadSha))
                    {
                        _uploadSha = sha;
                        _upload = [];
                    }

                    break;
                default:
                    reader.SkipValue();
                    break;
            }
        }

        // Only the first chunk names the image. A device with no such image
        // answers with the image group's error for an invalid image.
        if (offset == 0)
        {
            if (!_images.ContainsKey(number))
            {
                WriteGroupError(writer, 1, 13);
                return;
            }

            _uploadImage = number;
        }

        var target = _images[_uploadImage];
        if (offset == 0 && _upload.Length == 0 && RefuseOldUploads)
        {
            var version = $"{data[20]}.{data[21]}.{BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(22))}";
            if (!Newer(version, target.Primary.Version))
            {
                writer.WriteTextString("err");
                writer.WriteStartMap(2);
                writer.WriteTextString("group");
                writer.WriteInt32(1);
                writer.WriteTextString("rc");
                writer.WriteInt32(McuMgrException.ImageCurrentVersionIsNewer);
                writer.WriteEndMap();
                return;
            }
        }

        if (offset == _upload.Length)
        {
            _upload = [.. _upload, .. data];
            AcceptedOffsets.Add(offset);
            AcceptedImages.Add(_uploadImage);
            if (_upload.Length == _uploadLength)
            {
                target.Secondary = McuMgrImage.Parse(_upload);
                target.SecondaryPending = false;
                _uploadSha = [];
                _upload = [];
                writer.WriteTextString("rc");
                writer.WriteInt32(0);
                writer.WriteTextString("off");
                writer.WriteInt32(_uploadLength);
                return;
            }
        }

        writer.WriteTextString("rc");
        writer.WriteInt32(0);
        writer.WriteTextString("off");
        writer.WriteInt32(_upload.Length);
    }

    private void WriteSlots(CborWriter writer)
    {
        writer.WriteTextString("images");
        writer.WriteStartArray(null);
        foreach (var (number, image) in _images)
        {
            if (number != 1 || !SecondImageRunningSlotUnread)
            {
                WriteSlot(writer, number, 0, image.Primary, active: true, image.PrimaryConfirmed, pending: false);
            }

            if (image.Secondary is not null)
            {
                WriteSlot(writer, number, 1, image.Secondary, active: false, confirmed: false, image.SecondaryPending);
            }
        }

        writer.WriteEndArray();
    }

    private static void WriteSlot(CborWriter writer, int number, int slot, McuMgrImage image, bool active, bool confirmed, bool pending)
    {
        writer.WriteStartMap(null);
        writer.WriteTextString("image");
        writer.WriteInt32(number);
        writer.WriteTextString("slot");
        writer.WriteInt32(slot);
        writer.WriteTextString("version");
        writer.WriteTextString(image.Version);
        writer.WriteTextString("hash");
        writer.WriteByteString(image.Hash.Span);
        writer.WriteTextString("bootable");
        writer.WriteBoolean(true);
        writer.WriteTextString("pending");
        writer.WriteBoolean(pending);
        writer.WriteTextString("confirmed");
        writer.WriteBoolean(confirmed);
        writer.WriteTextString("active");
        writer.WriteBoolean(active);
        writer.WriteEndMap();
    }

    private static bool Newer(McuMgrImage a, McuMgrImage b) => Newer(a.Version, b.Version);

    private static bool Newer(string a, string b) => new Version(a).CompareTo(new Version(b)) > 0;
}
