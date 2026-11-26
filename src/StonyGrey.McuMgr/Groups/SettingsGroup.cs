// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Groups;

/// <summary>
/// Group 3: the device's settings, each a name and a value of bytes. A write
/// changes the value in memory. <see cref="Save"/> writes the values to the
/// device's storage.
/// </summary>
public sealed class SettingsGroup
{
    private const int Group = 3;
    private readonly McuMgrClient _client;

    internal SettingsGroup(McuMgrClient client)
    {
        _client = client;
    }

    /// <summary>
    /// Reads a setting. <paramref name="maxSize"/> limits the value the device
    /// returns. A longer value is cut to that length.
    /// </summary>
    public async Task<byte[]> Read(string name, int? maxSize = null, CancellationToken cancellationToken = default)
        => (await _client.Send(McuMgrOperation.Read, Group, 0, new CborMapBuilder().Add("name", name).Add("max_size", maxSize), cancellationToken).ConfigureAwait(false)).Bytes("val");

    public Task Write(string name, ReadOnlyMemory<byte> value, CancellationToken cancellationToken = default)
        => _client.Send(McuMgrOperation.Write, Group, 0, new CborMapBuilder().Add("name", name).Add("val", value), cancellationToken);

    /// <summary>
    /// Removes a setting from the device's storage. The value in memory stays
    /// as it is until the device restarts.
    /// </summary>
    public Task Delete(string name, CancellationToken cancellationToken = default)
        => _client.Send(McuMgrOperation.Write, Group, 1, new CborMapBuilder().Add("name", name), cancellationToken);

    /// <summary>Applies the settings written since the last commit to the subsystems that use them.</summary>
    public Task Commit(CancellationToken cancellationToken = default)
        => _client.Send(McuMgrOperation.Write, Group, 2, null, cancellationToken);

    /// <summary>Reads every setting from the device's storage into memory.</summary>
    public Task Load(CancellationToken cancellationToken = default)
        => _client.Send(McuMgrOperation.Read, Group, 3, null, cancellationToken);

    /// <summary>Writes the settings to the device's storage: all of them, or those under <paramref name="name"/>.</summary>
    public Task Save(string? name = null, CancellationToken cancellationToken = default)
        => _client.Send(McuMgrOperation.Write, Group, 3, new CborMapBuilder().Add("name", name), cancellationToken);
}
