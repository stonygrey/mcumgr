// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Text;

namespace StonyGrey.McuMgr.Tests;

public sealed class GroupTests
{
    private static (McuMgrClient Client, FakeDevice Device) Create(int frame = 512)
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0)) { MaxFrameLength = frame };
        return (new McuMgrClient(device), device);
    }

    [Fact]
    public async Task Memory_pools_are_read_from_the_map_Zephyr_names_tasks()
    {
        var client = new McuMgrClient(new FakeDevice(TestImage.Build(1, 0, 0)));

        var pool = Assert.Single(await client.Os.ReadMemoryPoolStatistics());

        Assert.Equal(new Groups.MemoryPoolStatistics("0", 1, 4096, 3000, 2500), pool);
    }

    [Fact]
    public async Task Os_reads_tasks_date_information_and_bootloader()
    {
        var (client, device) = Create();

        var task = Assert.Single(await client.Os.ReadTaskStatistics());
        Assert.Equal(("main", 2048L, 512L), (task.Name, task.StackSize, task.StackUsed));

        Assert.Equal("2026-11-24T08:00:00", await client.Os.ReadDateTime());
        await client.Os.WriteDateTime(new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero));
        Assert.StartsWith("2027-01-02T03:04:05", device.DateTimeText);

        Assert.Equal("Zephyr", await client.Os.ReadInformation());
        Assert.Equal("Zephyr fake 4.2.0", await client.Os.ReadInformation("a"));

        var bootloader = await client.Os.ReadBootloaderInformation();
        Assert.Equal(("MCUboot", 3, true), (bootloader.Name, bootloader.Mode, bootloader.NoDowngrade));
    }

    [Fact]
    public async Task Statistics_lists_groups_and_reads_counters()
    {
        var (client, _) = Create();

        Assert.Equal(["smp_svr_stats"], await client.Statistics.List());
        var counters = await client.Statistics.Read("smp_svr_stats");
        Assert.Equal(1234, counters["ticks"]);

        var error = await Assert.ThrowsAsync<McuMgrException>(() => client.Statistics.Read("absent"));
        Assert.Equal(2, error.Group);
    }

    [Fact]
    public async Task Settings_are_written_read_cut_deleted_and_stored()
    {
        var (client, device) = Create();

        await client.Settings.Write("app/name", Encoding.UTF8.GetBytes("verdigris"));
        Assert.Equal("verdigris", Encoding.UTF8.GetString(await client.Settings.Read("app/name")));
        Assert.Equal("verd", Encoding.UTF8.GetString(await client.Settings.Read("app/name", maxSize: 4)));

        await client.Settings.Commit();
        await client.Settings.Save();
        await client.Settings.Load();
        Assert.Equal((1, 1, 1), (device.Commits, device.Saves, device.Loads));

        await client.Settings.Delete("app/name");
        await Assert.ThrowsAsync<McuMgrException>(() => client.Settings.Read("app/name"));
    }

    [Fact]
    public async Task A_file_is_uploaded_in_chunks_and_downloaded_in_pieces()
    {
        var (client, device) = Create(frame: 200);
        var content = new byte[1500];
        new Random(7).NextBytes(content);
        var sent = new List<long>();

        await client.FileSystem.Upload("/lfs/log.bin", content, progress: new Immediate(sent.Add));

        Assert.Equal(content, device.Files["/lfs/log.bin"]);
        Assert.True(sent.Count > 5);
        Assert.Equal(1500, sent[^1]);

        Assert.Equal(1500, await client.FileSystem.ReadLength("/lfs/log.bin"));
        Assert.Equal(content, await client.FileSystem.Download("/lfs/log.bin"));

        await client.FileSystem.Close();
        Assert.Equal(1, device.FileCloses);

        var error = await Assert.ThrowsAsync<McuMgrException>(() => client.FileSystem.Download("/lfs/absent"));
        Assert.Equal(8, error.Group);
    }

    [Fact]
    public async Task A_file_hash_is_a_checksum_or_bytes()
    {
        var (client, device) = Create();
        device.Files["/lfs/a"] = Encoding.UTF8.GetBytes("hello");

        var checksum = await client.FileSystem.ReadHash("/lfs/a");
        Assert.Equal("crc32", checksum.Type);
        Assert.Equal(System.IO.Hashing.Crc32.HashToUInt32(device.Files["/lfs/a"]), (uint)checksum.Checksum!.Value);

        var hash = await client.FileSystem.ReadHash("/lfs/a", "sha256");
        Assert.Null(hash.Checksum);
        Assert.Equal(32, hash.Hash.Length);

        var types = await client.FileSystem.ReadHashTypes();
        Assert.Contains(types, t => t is { Name: "sha256", IsHash: true, Size: 32 });
        Assert.Contains(types, t => t is { Name: "crc32", IsHash: false, Size: 4 });
    }

    [Fact]
    public async Task Shell_returns_the_output_and_the_return_code()
    {
        var (client, _) = Create();

        var ok = await client.Shell.Execute(["kernel", "version"]);
        Assert.Equal(("kernel version ran", 0), (ok.Output, ok.ReturnCode));

        Assert.Equal(-22, (await client.Shell.Execute(["fail"])).ReturnCode);
    }

    [Fact]
    public async Task Enumeration_lists_the_groups_and_their_details()
    {
        var (client, _) = Create();

        Assert.Equal(8, await client.Enumeration.Count());
        Assert.Equal([0, 1, 2, 3, 8, 9, 10, 63], await client.Enumeration.List());

        var details = await client.Enumeration.ReadDetails([8, 9]);
        Assert.Equal(["fs mgmt", "shell mgmt"], details.Select(d => d.Name));
        Assert.Equal(8, (await client.Enumeration.ReadDetails()).Count);
    }

    [Fact]
    public async Task Zephyr_erase_storage_removes_the_settings()
    {
        var (client, device) = Create();
        await client.Settings.Write("a", new byte[] { 1 });

        await client.Zephyr.EraseStorage();

        Assert.Equal(1, device.StorageErases);
        Assert.Empty(device.Settings);
    }

    [Fact]
    public async Task A_command_the_device_lacks_is_an_error_and_a_custom_group_is_reachable()
    {
        var (client, _) = Create();

        // Group 64 is the first of the range a vendor may define.
        var error = await Assert.ThrowsAsync<McuMgrException>(() => client.Send(McuMgrOperation.Read, 64, 0));
        Assert.Null(error.Group);
        Assert.Equal(8, error.Code);
    }

    private sealed class Immediate(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}

public sealed class SerialFramingTests
{
    [Fact]
    public void Crc16_matches_the_xmodem_check_value()
    {
        Assert.Equal(0x31C3, Transports.SerialFraming.Crc16("123456789"u8));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(89)]
    [InlineData(90)]
    [InlineData(400)]
    public void A_frame_survives_the_lines_it_is_sent_as(int length)
    {
        var frame = new byte[length];
        new Random(length).NextBytes(frame);

        var lines = Transports.SerialFraming.Encode(frame);

        Assert.All(lines, line => Assert.InRange(line.Length, 4, 127));
        Assert.Equal([0x06, 0x09], lines[0][..2]);
        Assert.All(lines.Skip(1), line => Assert.Equal([0x04, 0x14], line[..2]));

        var decoder = new Transports.SerialFraming.Decoder();
        byte[]? decoded = null;
        // Console text between the lines is ignored.
        Assert.Null(decoder.Add("[00:00:01.000] <inf> app: started"u8));
        foreach (var line in lines)
        {
            Assert.Null(decoded);
            decoded = decoder.Add(line.AsSpan(0, line.Length - 1));
        }

        Assert.Equal(frame, decoded);
    }

    [Fact]
    public void A_packet_with_a_wrong_crc_is_dropped()
    {
        var lines = Transports.SerialFraming.Encode(new byte[20]);
        var text = lines[0].AsSpan(2, lines[0].Length - 3).ToArray();
        text[4] = (byte)(text[4] == 'A' ? 'B' : 'A');

        Assert.Null(new Transports.SerialFraming.Decoder().Add([0x06, 0x09, .. text]));
    }

    [Fact]
    public async Task A_command_runs_over_a_stream()
    {
        // The device end of the stream answers each request through the fake.
        var device = new FakeDevice(TestImage.Build(1, 0, 0));
        using var stream = new LoopStream(device);
        var client = new McuMgrClient(new Transports.StreamTransport(stream));

        Assert.Equal("hello", await client.Os.Echo("hello"));
        Assert.Equal("1.0.0", Assert.Single(await client.Image.List()).Version);
    }

    /// <summary>A stream whose far end decodes each request, passes it to the fake device, and queues the framed reply.</summary>
    private sealed class LoopStream(FakeDevice device) : Stream
    {
        private readonly Transports.SerialFraming.Decoder _decoder = new();
        private readonly MemoryStream _line = new();
        private readonly Queue<byte> _replies = new();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            foreach (var value in buffer.AsSpan(offset, count))
            {
                if (value != '\n')
                {
                    _line.WriteByte(value);
                    continue;
                }

                var frame = _decoder.Add(_line.GetBuffer().AsSpan(0, (int)_line.Length));
                _line.SetLength(0);
                if (frame is null)
                {
                    continue;
                }

                var reply = device.Exchange(frame).GetAwaiter().GetResult();
                foreach (var line in Transports.SerialFraming.Encode(reply))
                {
                    foreach (var b in line)
                    {
                        _replies.Enqueue(b);
                    }
                }
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = 0;
            while (read < count && _replies.TryDequeue(out var value))
            {
                buffer[offset + read++] = value;
            }

            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
