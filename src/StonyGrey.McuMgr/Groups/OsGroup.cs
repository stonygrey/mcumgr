// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Groups;

/// <summary>The size and count of the device's MCUmgr buffers.</summary>
public sealed record McuMgrParameters(int BufferSize, int BufferCount);

/// <summary>One thread, as the task statistics command reports it.</summary>
public sealed record TaskStatistics(string Name, int Priority, int Id, int State, long StackUsed, long StackSize, long ContextSwitches, long Runtime);

/// <summary>One memory pool, as the memory pool statistics command reports it.</summary>
public sealed record MemoryPoolStatistics(string Name, long BlockSize, long Blocks, long Free, long MinimumFree);

/// <summary>The bootloader's name and, for MCUboot, its mode and whether it refuses downgrades.</summary>
public sealed record BootloaderInformation(string Name, int? Mode, bool NoDowngrade);

/// <summary>Group 0: echo, statistics of the running system, date and time, reset, and information.</summary>
public sealed class OsGroup
{
    private const int Group = 0;
    private readonly McuMgrClient _client;

    internal OsGroup(McuMgrClient client)
    {
        _client = client;
    }

    public async Task<string> Echo(string text, CancellationToken cancellationToken = default)
        => (await _client.Send(McuMgrOperation.Write, Group, 0, new CborMapBuilder().Add("d", text), cancellationToken).ConfigureAwait(false)).Text("r");

    public async Task<IReadOnlyList<TaskStatistics>> ReadTaskStatistics(CancellationToken cancellationToken = default)
    {
        var reply = await _client.Send(McuMgrOperation.Read, Group, 2, null, cancellationToken).ConfigureAwait(false);
        return [.. reply.Map("tasks").Select(task =>
        {
            var t = McuMgrReply.Of(task.Value);
            return new TaskStatistics(task.Key, (int)t.Number("prio"), (int)t.Number("tid"), (int)t.Number("state"), t.Number("stkuse"), t.Number("stksiz"), t.Number("cswcnt"), t.Number("runtime"));
        })];
    }

    public async Task<IReadOnlyList<MemoryPoolStatistics>> ReadMemoryPoolStatistics(CancellationToken cancellationToken = default)
    {
        var reply = await _client.Send(McuMgrOperation.Read, Group, 3, null, cancellationToken).ConfigureAwait(false);
        // Zephyr returns the pools in a map named "tasks", one entry for each
        // heap, with the heap's index as the name. It leaves out the block
        // size, which is 1 byte, unless it was built to send it.
        return [.. reply.Map("tasks").Where(f => f.Value is Dictionary<string, object?>).Select(pool =>
        {
            var p = McuMgrReply.Of(pool.Value);
            return new MemoryPoolStatistics(pool.Key, p.Number("blksiz", 1), p.Number("nblks"), p.Number("nfree"), p.Number("min"));
        })];
    }

    /// <summary>The device's date and time, in the text form it reports, for example <c>2026-11-24T08:00:00</c>.</summary>
    public async Task<string> ReadDateTime(CancellationToken cancellationToken = default)
        => (await _client.Send(McuMgrOperation.Read, Group, 4, null, cancellationToken).ConfigureAwait(false)).Text("datetime");

    public Task WriteDateTime(DateTimeOffset value, CancellationToken cancellationToken = default)
        => _client.Send(McuMgrOperation.Write, Group, 4, new CborMapBuilder().Add("datetime", value.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz")), cancellationToken);

    /// <summary>
    /// Asks the device to reset. It replies and then resets after a short
    /// delay, 250 ms by default. <paramref name="force"/> overrides a reset
    /// that the device's application would refuse.
    /// </summary>
    public Task Reset(bool force = false, CancellationToken cancellationToken = default)
        => _client.Send(McuMgrOperation.Write, Group, 5, new CborMapBuilder().Add("force", force ? 1 : null), cancellationToken);

    public async Task<McuMgrParameters> ReadParameters(CancellationToken cancellationToken = default)
    {
        var reply = await _client.Send(McuMgrOperation.Read, Group, 6, null, cancellationToken).ConfigureAwait(false);
        return new McuMgrParameters((int)reply.Number("buf_size"), (int)reply.Number("buf_count"));
    }

    /// <summary>
    /// Information about the running system, as the <c>uname</c> command gives
    /// it. <paramref name="format"/> selects the fields, for example <c>a</c>
    /// for all of them. Null gives the kernel name.
    /// </summary>
    public async Task<string> ReadInformation(string? format = null, CancellationToken cancellationToken = default)
        => (await _client.Send(McuMgrOperation.Read, Group, 7, new CborMapBuilder().Add("format", format), cancellationToken).ConfigureAwait(false)).Text("output");

    public async Task<BootloaderInformation> ReadBootloaderInformation(CancellationToken cancellationToken = default)
    {
        var name = (await _client.Send(McuMgrOperation.Read, Group, 8, null, cancellationToken).ConfigureAwait(false)).Text("bootloader");
        if (name != "MCUboot")
        {
            return new BootloaderInformation(name, null, false);
        }

        var mode = await _client.Send(McuMgrOperation.Read, Group, 8, new CborMapBuilder().Add("query", "mode"), cancellationToken).ConfigureAwait(false);
        return new BootloaderInformation(name, (int)mode.Number("mode", -1), mode.Flag("no-downgrade"));
    }
}
