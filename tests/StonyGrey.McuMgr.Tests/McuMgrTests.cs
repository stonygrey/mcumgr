// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;

namespace StonyGrey.McuMgr.Tests;

public sealed class McuMgrImageTests
{
    [Fact]
    public void Parse_reads_the_version_and_the_hash()
    {
        var file = TestImage.Build(1, 2, 300);

        var image = McuMgrImage.Parse(file);

        Assert.Equal("1.2.300", image.Version);
        Assert.Equal(32, image.Hash.Length);
        Assert.True(image.Hash.Span.SequenceEqual(file.AsSpan(file.Length - 32)));
    }

    [Fact]
    public void Parse_skips_a_protected_tlv_area()
    {
        var file = TestImage.Build(1, 0, 0, protectedArea: true);

        Assert.True(McuMgrImage.Parse(file).Hash.Span.SequenceEqual(file.AsSpan(file.Length - 32)));
    }

    [Fact]
    public void Parse_refuses_a_file_that_is_not_an_image()
    {
        Assert.Throws<FormatException>(() => McuMgrImage.Parse(new byte[100]));
        Assert.Throws<FormatException>(() => McuMgrImage.Parse(TestImage.Build(1, 0, 0)[..^40]));
    }
}

public sealed class McuMgrClientTests
{
    [Fact]
    public async Task Echo_returns_the_text()
    {
        var client = new McuMgrClient(new FakeDevice(TestImage.Build(1, 0, 0)));

        Assert.Equal("hello", await client.Os.Echo("hello"));
    }

    [Fact]
    public async Task Parameters_and_image_list_are_read()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0)) { BufferSize = 1024 };
        var client = new McuMgrClient(device);

        var parameters = await client.Os.ReadParameters();
        var slots = await client.Image.List();

        Assert.Equal(1024, parameters.BufferSize);
        var slot = Assert.Single(slots);
        Assert.Equal("1.0.0", slot.Version);
        Assert.True(slot.Active);
        Assert.True(slot.Confirmed);
    }

    [Fact]
    public async Task An_unknown_command_reply_becomes_an_exception()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0)) { RefuseOldUploads = true };
        var client = new McuMgrClient(device);
        var old = TestImage.Build(0, 9, 0);

        var error = await Assert.ThrowsAsync<McuMgrException>(() => client.Image.UploadChunk(old.AsMemory(0, 64), 0, old.Length, new byte[32]));

        Assert.Equal(1, error.Group);
        Assert.Equal(McuMgrException.ImageCurrentVersionIsNewer, error.Code);
    }
}

public sealed class FirmwareUpdaterTests
{
    private static async Task<IList<FirmwareUpdateProgress>> Run(FakeDevice device, byte[] file)
        => await new FirmwareUpdater(device).Update(McuMgrImage.Parse(file)).ToList().ToTask();

    [Fact]
    public async Task An_update_uploads_tests_resets_and_confirms()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0));
        var file = TestImage.Build(1, 0, 1);

        var progress = await Run(device, file);

        Assert.Equal("1.0.1", device.RunningVersion);
        Assert.True(device.RunningConfirmed);
        Assert.Equal(1, device.Resets);
        Assert.Equal(
            [FirmwareUpdateStep.Checking, FirmwareUpdateStep.Uploading, FirmwareUpdateStep.Testing, FirmwareUpdateStep.Resetting, FirmwareUpdateStep.Confirming],
            progress.Select(p => p.Step).Distinct());
        Assert.Equal(file.Length, progress.Last(p => p.Step == FirmwareUpdateStep.Uploading).BytesSent);
    }

    [Fact]
    public async Task Every_frame_fits_the_transport_and_the_device_buffer()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0)) { MaxFrameLength = 2048, BufferSize = 300 };

        await Run(device, TestImage.Build(1, 0, 1));

        // The first chunk carries the image's length and SHA-256, so it holds
        // less data than the chunks after it.
        var lengths = device.AcceptedOffsets.Zip(device.AcceptedOffsets.Skip(1), (a, b) => b - a).ToList();
        Assert.All(lengths, length => Assert.InRange(length, 1, 300 - 8));
        Assert.True(lengths.Count > 10);
    }

    [Fact]
    public async Task A_chunk_is_sent_again_after_the_transport_fails()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0));
        var file = TestImage.Build(1, 0, 1);
        var updater = new FirmwareUpdater(device);
        var failed = false;

        await updater.Update(McuMgrImage.Parse(file))
            .Do(p =>
            {
                if (!failed && p.Step == FirmwareUpdateStep.Uploading && p.BytesSent > 1000)
                {
                    failed = true;
                    device.FailNextExchanges = 2;
                }
            })
            .ToList().ToTask();

        Assert.True(failed);
        Assert.Equal("1.0.1", device.RunningVersion);
        Assert.Equal(device.AcceptedOffsets.Distinct().Count(), device.AcceptedOffsets.Count);
    }

    [Fact]
    public async Task An_interrupted_upload_continues_from_the_devices_offset()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0));
        var file = TestImage.Build(1, 0, 1);
        var image = McuMgrImage.Parse(file);

        // The first attempt is cancelled part of the way through the upload.
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new FirmwareUpdater(device).Update(image)
            .Do(p =>
            {
                if (p.Step == FirmwareUpdateStep.Uploading && p.BytesSent > 2000)
                {
                    cancel.Cancel();
                }
            })
            .ToTask(cancel.Token));
        var sentFirst = device.AcceptedOffsets.Count;
        Assert.Equal("1.0.0", device.RunningVersion);

        await Run(device, file);

        Assert.Equal("1.0.1", device.RunningVersion);
        // The second attempt sent only the rest: no offset was accepted twice.
        Assert.True(device.AcceptedOffsets.Count > sentFirst);
        Assert.Equal(device.AcceptedOffsets.Distinct().Count(), device.AcceptedOffsets.Count);
    }

    [Fact]
    public async Task An_image_that_is_not_newer_is_refused_at_the_first_chunk()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 5));

        var error = await Assert.ThrowsAsync<McuMgrException>(() => Run(device, TestImage.Build(1, 0, 4)));

        Assert.Equal(McuMgrException.ImageCurrentVersionIsNewer, error.Code);
        Assert.Empty(device.AcceptedOffsets);
        Assert.Equal(0, device.Resets);
    }

    [Fact]
    public async Task An_image_the_bootloader_refuses_is_reported_as_not_installed()
    {
        // This device accepts the upload of an older image. Its bootloader
        // does not exchange the slots for it.
        var device = new FakeDevice(TestImage.Build(1, 0, 5)) { RefuseOldUploads = false };

        var error = await Assert.ThrowsAsync<FirmwareNotInstalledException>(() => Run(device, TestImage.Build(1, 0, 4)));

        Assert.Equal("1.0.5", error.RunningVersion);
        Assert.Equal("1.0.5", device.RunningVersion);
    }

    [Fact]
    public async Task The_running_image_is_not_sent_again()
    {
        var file = TestImage.Build(1, 0, 0);
        var device = new FakeDevice(file);

        var progress = await Run(device, file);

        Assert.Empty(device.AcceptedOffsets);
        Assert.Equal(0, device.Resets);
        Assert.Equal([FirmwareUpdateStep.Checking], progress.Select(p => p.Step));
    }

    [Fact]
    public async Task An_image_that_is_never_confirmed_is_exchanged_back()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0));
        var file = TestImage.Build(1, 0, 1);
        var image = McuMgrImage.Parse(file);
        var client = new McuMgrClient(device);
        var sha = System.Security.Cryptography.SHA256.HashData(file);
        for (var offset = 0; offset < file.Length;)
        {
            offset = await client.Image.UploadChunk(file.AsMemory(offset, Math.Min(200, file.Length - offset)), offset, file.Length, sha);
        }

        await client.Image.Test(image.Hash);
        await client.Os.Reset();
        Assert.Equal("1.0.1", device.RunningVersion);
        Assert.False(device.RunningConfirmed);

        device.Reset();

        Assert.Equal("1.0.0", device.RunningVersion);
        Assert.True(device.RunningConfirmed);
    }

    [Fact]
    public async Task Two_images_are_uploaded_and_tested_before_one_reset()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0), TestImage.Build(2, 0, 0));
        var images = new Dictionary<int, McuMgrImage>
        {
            [0] = McuMgrImage.Parse(TestImage.Build(1, 0, 1)),
            [1] = McuMgrImage.Parse(TestImage.Build(2, 0, 1)),
        };

        var progress = await new FirmwareUpdater(device).Update(images).ToList().ToTask();

        Assert.Equal("1.0.1", device.VersionOf(0));
        Assert.Equal("2.0.1", device.VersionOf(1));
        Assert.True(device.ConfirmedOf(0));
        Assert.True(device.ConfirmedOf(1));
        Assert.Equal(1, device.Resets);
        Assert.Equal([0, 1], device.AcceptedImages.Distinct());
        Assert.Equal(
            [(FirmwareUpdateStep.Uploading, 0), (FirmwareUpdateStep.Testing, 0), (FirmwareUpdateStep.Uploading, 1), (FirmwareUpdateStep.Testing, 1), (FirmwareUpdateStep.Resetting, 0), (FirmwareUpdateStep.Confirming, 0), (FirmwareUpdateStep.Confirming, 1)],
            progress.Skip(1).Select(p => (p.Step, p.Image)).Distinct());
    }

    [Fact]
    public async Task An_image_whose_running_slot_is_not_listed_is_installed_and_not_confirmed()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0), TestImage.Build(2, 0, 0)) { SecondImageRunningSlotUnread = true };
        var images = new Dictionary<int, McuMgrImage>
        {
            [0] = McuMgrImage.Parse(TestImage.Build(1, 0, 1)),
            [1] = McuMgrImage.Parse(TestImage.Build(2, 0, 1)),
        };

        var progress = await new FirmwareUpdater(device).Update(images).ToList().ToTask();

        Assert.Equal("1.0.1", device.VersionOf(0));
        Assert.Equal("2.0.1", device.VersionOf(1));
        Assert.True(device.ConfirmedOf(0));
        Assert.False(device.ConfirmedOf(1));
        Assert.DoesNotContain(progress, p => p.Step == FirmwareUpdateStep.Confirming && p.Image == 1);
    }

    [Fact]
    public async Task An_image_the_device_already_runs_is_left_alone()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0), TestImage.Build(2, 0, 0));
        var images = new Dictionary<int, McuMgrImage>
        {
            [0] = McuMgrImage.Parse(TestImage.Build(1, 0, 0)),
            [1] = McuMgrImage.Parse(TestImage.Build(2, 0, 1)),
        };

        await new FirmwareUpdater(device).Update(images).ToList().ToTask();

        Assert.Equal("1.0.0", device.VersionOf(0));
        Assert.Equal("2.0.1", device.VersionOf(1));
        Assert.Equal([1], device.AcceptedImages.Distinct());
        Assert.Equal(1, device.Resets);
    }

    [Fact]
    public async Task An_upload_to_an_image_the_device_does_not_have_is_refused()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0));
        var images = new Dictionary<int, McuMgrImage> { [1] = McuMgrImage.Parse(TestImage.Build(2, 0, 1)) };

        var error = await Assert.ThrowsAsync<McuMgrException>(() => new FirmwareUpdater(device).Update(images).ToList().ToTask());

        Assert.Equal(1, error.Group);
        Assert.Equal(0, device.Resets);
    }

    [Fact]
    public async Task The_image_list_is_asked_for_again_while_the_device_restarts()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0)) { FailExchangesAfterReset = 2 };

        await Run(device, TestImage.Build(1, 0, 1));

        Assert.Equal("1.0.1", device.RunningVersion);
        Assert.True(device.RunningConfirmed);
    }

    [Fact]
    public async Task A_device_with_no_image_state_write_is_reset_without_a_test_mark()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0)) { DirectXip = true };

        var progress = await Run(device, TestImage.Build(1, 0, 1));

        Assert.Equal("1.0.1", device.RunningVersion);
        Assert.Equal(1, device.Resets);
        Assert.DoesNotContain(progress, p => p.Step == FirmwareUpdateStep.Confirming);
    }

    [Fact]
    public async Task An_older_image_on_a_device_with_no_image_state_write_is_reported_as_not_installed()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 5)) { DirectXip = true, RefuseOldUploads = false };

        var error = await Assert.ThrowsAsync<FirmwareNotInstalledException>(() => Run(device, TestImage.Build(1, 0, 4)));

        Assert.Equal("1.0.5", error.RunningVersion);
    }

    [Fact]
    public async Task The_reset_is_waited_for_when_the_command_opens_the_connection()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0)) { ResetDelay = TimeSpan.FromMilliseconds(300) };
        var updater = new FirmwareUpdater(device);

        await updater.Update(McuMgrImage.Parse(TestImage.Build(1, 0, 1)))
            .Do(p =>
            {
                // The connection closes before the reset command is sent.
                if (p.Step == FirmwareUpdateStep.Resetting)
                {
                    device.Disconnect();
                }
            })
            .ToList().ToTask();

        Assert.Equal("1.0.1", device.RunningVersion);
        Assert.True(device.RunningConfirmed);
    }
}
