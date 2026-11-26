// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Groups;

/// <summary>What a shell command printed, and the value it returned. Zero is success.</summary>
public sealed record ShellResult(string Output, int ReturnCode);

/// <summary>Group 9: runs a command of the device's shell.</summary>
public sealed class ShellGroup
{
    private const int Group = 9;
    private readonly McuMgrClient _client;

    internal ShellGroup(McuMgrClient client)
    {
        _client = client;
    }

    /// <summary>Runs a command given as its words, for example <c>"kernel", "version"</c>.</summary>
    public async Task<ShellResult> Execute(IEnumerable<string> arguments, CancellationToken cancellationToken = default)
    {
        var reply = await _client.Send(McuMgrOperation.Write, Group, 0, new CborMapBuilder().Add("argv", arguments.ToArray()), cancellationToken).ConfigureAwait(false);
        return new ShellResult(reply.Text("o"), (int)reply.Number("ret"));
    }

    public Task<ShellResult> Execute(CancellationToken cancellationToken, params string[] arguments)
        => Execute(arguments, cancellationToken);
}
