// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Groups;

/// <summary>Group 63: commands specific to Zephyr.</summary>
public sealed class ZephyrGroup
{
    private const int Group = 63;
    private readonly McuMgrClient _client;

    internal ZephyrGroup(McuMgrClient client)
    {
        _client = client;
    }

    /// <summary>
    /// Erases the device's storage partition, which holds its settings and,
    /// on many devices, its keys. The data cannot be recovered.
    /// </summary>
    public Task EraseStorage(CancellationToken cancellationToken = default)
        => _client.Send(McuMgrOperation.Write, Group, 0, null, cancellationToken);
}
