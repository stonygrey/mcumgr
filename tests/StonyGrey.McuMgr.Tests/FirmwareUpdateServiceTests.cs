// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using StonyGrey.McuMgr.Core;

namespace StonyGrey.McuMgr.Tests;

public sealed class FirmwareUpdateServiceTests
{
    [Fact]
    public async Task A_call_during_an_update_returns_the_task_of_that_update()
    {
        var device = new FakeDevice(TestImage.Build(1, 0, 0)) { ResetDelay = TimeSpan.FromMilliseconds(300) };
        using var session = new DeviceSession();
        await session.Open("device", device);
        using var service = new FirmwareUpdateService(session);
        var images = new Dictionary<int, McuMgrImage> { [0] = McuMgrImage.Parse(TestImage.Build(1, 0, 1)) };

        var first = service.Update(images);
        var second = service.Update(images);

        Assert.True(service.State.IsRunning);
        Assert.False(second.IsCompleted);
        await second;
        Assert.True(first.IsCompleted);
        Assert.True(service.State.Completed);
        Assert.Equal(1, device.Resets);
    }
}
