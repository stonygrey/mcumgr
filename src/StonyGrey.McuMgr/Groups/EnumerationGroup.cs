// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Groups;

/// <summary>A command group the device serves: its number, and its name and command count when the device gives them.</summary>
public sealed record GroupDetails(int Group, string? Name, int? Handlers);

/// <summary>Group 10: the command groups the device was built with.</summary>
public sealed class EnumerationGroup
{
    private const int Group = 10;
    private readonly McuMgrClient _client;

    internal EnumerationGroup(McuMgrClient client)
    {
        _client = client;
    }

    public async Task<int> Count(CancellationToken cancellationToken = default)
        => (int)(await _client.Send(McuMgrOperation.Read, Group, 0, null, cancellationToken).ConfigureAwait(false)).Number("count");

    /// <summary>The numbers of the groups the device serves.</summary>
    public async Task<IReadOnlyList<int>> List(CancellationToken cancellationToken = default)
        => [.. (await _client.Send(McuMgrOperation.Read, Group, 1, null, cancellationToken).ConfigureAwait(false)).List("groups").OfType<long>().Select(g => (int)g)];

    /// <summary>The details of the given groups, or of every group when none is given.</summary>
    public async Task<IReadOnlyList<GroupDetails>> ReadDetails(IEnumerable<int>? groups = null, CancellationToken cancellationToken = default)
    {
        var reply = await _client.Send(McuMgrOperation.Read, Group, 3, new CborMapBuilder().Add("groups", groups?.ToArray()), cancellationToken).ConfigureAwait(false);
        return [.. reply.List("groups").Select(entry =>
        {
            var g = McuMgrReply.Of(entry);
            return new GroupDetails((int)g.Number("group"), g.TextOrNull("name"), g.Has("handlers") ? (int)g.Number("handlers") : null);
        })];
    }
}
