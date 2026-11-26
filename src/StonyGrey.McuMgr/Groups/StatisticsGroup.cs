// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Groups;

/// <summary>Group 2: the named counters a device keeps, in named groups.</summary>
public sealed class StatisticsGroup
{
    private const int Group = 2;
    private readonly McuMgrClient _client;

    internal StatisticsGroup(McuMgrClient client)
    {
        _client = client;
    }

    /// <summary>The names of the statistics groups the device has.</summary>
    public async Task<IReadOnlyList<string>> List(CancellationToken cancellationToken = default)
        => [.. (await _client.Send(McuMgrOperation.Read, Group, 1, null, cancellationToken).ConfigureAwait(false)).List("stat_list").OfType<string>()];

    /// <summary>The counters of one statistics group, by name.</summary>
    public async Task<IReadOnlyDictionary<string, long>> Read(string name, CancellationToken cancellationToken = default)
    {
        var reply = await _client.Send(McuMgrOperation.Read, Group, 0, new CborMapBuilder().Add("name", name), cancellationToken).ConfigureAwait(false);
        return reply.Map("fields").Where(f => f.Value is long).ToDictionary(f => f.Key, f => (long)f.Value!);
    }
}
