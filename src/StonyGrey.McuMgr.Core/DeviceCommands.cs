// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using StonyGrey.McuMgr.Groups;

namespace StonyGrey.McuMgr.Core;

/// <summary>Every command of the tool and the application, defined once.</summary>
public static class DeviceCommands
{
    private static readonly Parameter Name = new("name", "The setting's name, for example bt/name.");
    private static readonly Parameter Path = new("path", "The file's path on the device, for example /lfs1/app.log.");
    private static readonly Parameter Hash = new("hash", "The image's hash, as the image list prints it.", ParameterKind.Hex);

    public static IReadOnlyList<DeviceCommand> All { get; } =
    [
        new("os", "echo", "Sends text and shows what the device returns.", [new("text", "The text to send.")],
            async (c, a, ct) => new Report(await c.Os.Echo(a.Text("text"), ct))),
        new("os", "info", "Shows the kernel, the board, the bootloader, and the MCUmgr buffers.", [], Information),
        new("os", "tasks", "Lists the device's threads.", [],
            async (c, _, ct) => Report.Table(
                ["Thread", "Priority", "State", "Stack used", "Stack size"],
                (await c.Os.ReadTaskStatistics(ct)).Select(t => Row(t.Name, t.Priority, t.State, t.StackUsed, t.StackSize)))),
        new("os", "memory", "Lists the device's heaps.", [],
            async (c, _, ct) => Report.Table(
                ["Heap", "Bytes", "Free", "Least free"],
                (await c.Os.ReadMemoryPoolStatistics(ct)).Select(p => Row(p.Name, p.Blocks * p.BlockSize, p.Free * p.BlockSize, p.MinimumFree * p.BlockSize)))),
        new("os", "time", "Shows the device's date and time.", [],
            async (c, _, ct) => new Report(await c.Os.ReadDateTime(ct))),
        new("os", "set-time", "Sets the device's date and time to this computer's.", [],
            async (c, _, ct) =>
            {
                await c.Os.WriteDateTime(DateTimeOffset.Now, ct);
                return new Report("The time is set.");
            }),
        new("os", "reset", "Resets the device.", [],
            async (c, _, ct) =>
            {
                await c.Os.Reset(cancellationToken: ct);
                return new Report("The device acknowledged the reset.");
            }),

        new("image", "list", "Lists the images in the device's slots.", [],
            async (c, _, ct) => Slots(await c.Image.List(ct))),
        new("image", "test", "Marks an image to be started once, on trial, at the next reset.", [Hash],
            async (c, a, ct) => Slots(await c.Image.Test(a.Bytes("hash"), ct))),
        new("image", "confirm", "Confirms an image, so that MCUboot keeps it. With no hash, the running image is confirmed.", [Hash with { Optional = true }],
            async (c, a, ct) => Slots(a.BytesOrNull("hash") is { } hash ? await c.Image.Confirm(hash, ct) : await c.Image.Confirm(cancellationToken: ct))),
        new("image", "erase", "Erases the slot an upload goes to.", [],
            async (c, _, ct) =>
            {
                await c.Image.Erase(cancellationToken: ct);
                return new Report("The slot is erased.");
            }),
        new("image", "slots", "Shows the size of each slot.", [],
            async (c, _, ct) => Report.Table(
                ["Image", "Slot", "Bytes"],
                (await c.Image.ReadSlotInformation(ct)).Select(s => Row(s.Image, s.Slot, s.Size)))),

        new("stat", "list", "Lists the groups of counters.", [],
            async (c, _, ct) => Report.Table(["Group"], (await c.Statistics.List(ct)).Select(g => Row(g)))),
        new("stat", "read", "Shows the counters of one group.", [new("group", "The group's name.")],
            async (c, a, ct) => Report.Table(["Counter", "Value"], (await c.Statistics.Read(a.Text("group"), ct)).Select(s => Row(s.Key, s.Value)))),

        new("settings", "read", "Shows a setting's value, in hexadecimal.", [Name],
            async (c, a, ct) => new Report(Hex(await c.Settings.Read(a.Text("name"), cancellationToken: ct)))),
        new("settings", "write", "Changes a setting in memory.", [Name, new("value", "The value, in hexadecimal.", ParameterKind.Hex)],
            async (c, a, ct) =>
            {
                await c.Settings.Write(a.Text("name"), a.Bytes("value"), ct);
                return new Report("The setting is written.");
            }),
        new("settings", "delete", "Removes a setting from storage.", [Name],
            async (c, a, ct) =>
            {
                await c.Settings.Delete(a.Text("name"), ct);
                return new Report("The setting is deleted from storage.");
            }),
        new("settings", "save", "Writes the settings to storage.", [],
            async (c, _, ct) =>
            {
                await c.Settings.Save(cancellationToken: ct);
                return new Report("The settings are saved.");
            }),
        new("settings", "load", "Reads the settings from storage.", [],
            async (c, _, ct) =>
            {
                await c.Settings.Load(ct);
                return new Report("The settings are loaded.");
            }),

        new("fs", "download", "Copies a file from the device.", [Path],
            async (c, a, ct) =>
            {
                var content = await c.FileSystem.Download(a.Text("path"), cancellationToken: ct);
                return new Report($"{content.Length} bytes", File: content, FileName: System.IO.Path.GetFileName(a.Text("path")));
            }),
        new("fs", "upload", "Copies a file to the device.", [new("file", "The file to send.", ParameterKind.InputFile), Path],
            async (c, a, ct) =>
            {
                await c.FileSystem.Upload(a.Text("path"), a.Bytes("file"), cancellationToken: ct);
                return new Report($"{a.Bytes("file").Length} bytes");
            }),
        new("fs", "length", "Shows the length of a file on the device.", [Path],
            async (c, a, ct) => new Report($"{await c.FileSystem.ReadLength(a.Text("path"), ct)} bytes")),
        new("fs", "hash", "Shows the hash or checksum of a file on the device.", [Path, new("type", "The type, for example sha256 or crc32. The default is the device's.", Optional: true)],
            async (c, a, ct) =>
            {
                var hash = await c.FileSystem.ReadHash(a.Text("path"), a.TextOrNull("type"), cancellationToken: ct);
                return new Report($"{hash.Type} of {hash.Length} bytes: {(hash.Checksum is { } checksum ? checksum.ToString("x8") : Hex(hash.Hash.ToArray()))}");
            }),

        new("shell", "run", "Runs a command in the device's shell.", [new("command", "The shell command and its arguments.", ParameterKind.Words)],
            async (c, a, ct) =>
            {
                var result = await c.Shell.Execute(a.Words("command"), ct);
                return new Report($"{result.Output.TrimEnd()}\nReturn code {result.ReturnCode}");
            }),

        new("device", "groups", "Lists the command groups the device has.", [],
            async (c, _, ct) => Report.Table(
                ["Group", "Name", "Commands"],
                (await c.Enumeration.ReadDetails(cancellationToken: ct)).Select(g => Row(g.Group, g.Name ?? string.Empty, g.Handlers?.ToString() ?? string.Empty)))),
        new("device", "erase-storage", "Erases the device's storage partition.", [],
            async (c, _, ct) =>
            {
                await c.Zephyr.EraseStorage(ct);
                return new Report("The storage partition is erased.");
            }),
    ];

    private static async Task<Report> Information(McuMgrClient client, Arguments arguments, CancellationToken cancellationToken)
    {
        var rows = new List<IReadOnlyList<string>> { Row("System", await client.Os.ReadInformation("a", cancellationToken)) };

        // A device may have been built without either of these commands.
        try
        {
            var bootloader = await client.Os.ReadBootloaderInformation(cancellationToken);
            rows.Add(Row("Bootloader", $"{bootloader.Name}, mode {bootloader.Mode}, downgrade prevention {(bootloader.NoDowngrade ? "on" : "off")}"));
        }
        catch (McuMgrException)
        {
        }

        try
        {
            var parameters = await client.Os.ReadParameters(cancellationToken);
            rows.Add(Row("MCUmgr buffers", $"{parameters.BufferCount} of {parameters.BufferSize} bytes"));
        }
        catch (McuMgrException)
        {
        }

        return Report.Table(["Item", "Value"], rows);
    }

    private static Report Slots(IReadOnlyList<ImageSlot> slots) => Report.Table(
        ["Image", "Slot", "Version", "State", "Hash"],
        slots.Select(s => Row(
            s.Image,
            s.Slot,
            s.Version,
            string.Join(", ", new[] { s.Active ? "running" : null, s.Confirmed ? "confirmed" : null, s.Pending ? "pending" : null, s.Permanent ? "permanent" : null }.Where(x => x is not null)),
            Hex(s.Hash.ToArray()))));

    private static IReadOnlyList<string> Row(params object[] cells) => [.. cells.Select(c => c.ToString() ?? string.Empty)];

    private static string Hex(byte[] bytes) => System.Convert.ToHexString(bytes).ToLowerInvariant();
}
