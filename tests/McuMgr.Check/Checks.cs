// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.IO.Hashing;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Security.Cryptography;

namespace StonyGrey.McuMgr.Check;

/// <summary>
/// Every command of StonyGrey.McuMgr, run against the test server in
/// firmware/smp_server through whichever transport the caller opened.
/// </summary>
internal static class Checks
{
    /// <summary>
    /// Runs the commands and writes one line for each to <paramref
    /// name="output"/>. With <paramref name="imagePath"/>, the last step
    /// installs that image. Returns the number of commands that failed.
    /// </summary>
    public static async Task<int> Run(IMcuMgrTransport transport, string? imagePath, TextWriter output)
    {
        var client = new McuMgrClient(transport);
        var failures = 0;

        // MCUmgr's general code for a command the device was built without.
        const int NotSupported = 8;

        async Task Step(string name, Func<Task<string>> command)
        {
            try
            {
                output.WriteLine($"ok    {name}: {await command()}");
            }
            catch (McuMgrException ex) when (ex.Group is null && ex.Code == NotSupported)
            {
                output.WriteLine($"none  {name}: the device does not have this command");
            }
            catch (Exception ex)
            {
                failures++;
                output.WriteLine($"FAIL  {name}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        void Expect(bool condition, string what)
        {
            if (!condition)
            {
                throw new InvalidOperationException($"expected {what}");
            }
        }

        output.WriteLine("-- OS");
        await Step("echo", async () =>
        {
            var text = await client.Os.Echo("hello");
            Expect(text == "hello", "the text sent");
            return text;
        });
        await Step("task statistics", async () =>
        {
            var tasks = await client.Os.ReadTaskStatistics();
            Expect(tasks.Count > 0, "at least one task");
            return string.Join(", ", tasks.Select(t => $"{t.Name} prio {t.Priority} stack {t.StackUsed}/{t.StackSize}"));
        });
        await Step("memory pool statistics", async () =>
        {
            var pools = await client.Os.ReadMemoryPoolStatistics();
            Expect(pools.Count > 0, "at least one pool");
            return string.Join(", ", pools.Select(p => $"{p.Name} blocks {p.Blocks} free {p.Free} min {p.MinimumFree}"));
        });
        await Step("write date and time", async () =>
        {
            await client.Os.WriteDateTime(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
            return "2026-11-24T12:00:00";
        });
        await Step("read date and time", async () =>
        {
            var value = await client.Os.ReadDateTime();
            Expect(value.StartsWith("2026-11-24T12:00", StringComparison.Ordinal), "the time that was written");
            return value;
        });
        await Step("parameters", async () =>
        {
            var parameters = await client.Os.ReadParameters();
            Expect(parameters.BufferSize > 0, "a buffer size");
            return $"buffer {parameters.BufferSize} bytes, {parameters.BufferCount} buffers";
        });
        await Step("information", async () => await client.Os.ReadInformation());
        await Step("information, all fields", async () =>
        {
            var value = await client.Os.ReadInformation("a");
            Expect(value.Contains("Zephyr", StringComparison.Ordinal), "the kernel name");
            return value;
        });
        await Step("bootloader information", async () =>
        {
            var info = await client.Os.ReadBootloaderInformation();
            Expect(info.Name == "MCUboot", "MCUboot");
            return $"{info.Name}, mode {info.Mode}, no downgrade {info.NoDowngrade}";
        });

        output.WriteLine("-- Statistics");
        IReadOnlyList<string> groups = [];
        await Step("list", async () =>
        {
            groups = await client.Statistics.List();
            Expect(groups.Contains("server"), "the group \"server\"");
            return string.Join(", ", groups);
        });
        foreach (var group in groups)
        {
            await Step($"read {group}", async () =>
            {
                var values = await client.Statistics.Read(group);
                Expect(values.Count > 0, "at least one counter");
                return string.Join(", ", values.Select(v => $"{v.Key}={v.Value}"));
            });
        }

        output.WriteLine("-- Settings");
        byte[] stored = [1, 2, 3, 4];
        await Step("write", async () =>
        {
            await client.Settings.Write("test/value", stored);
            return Convert.ToHexString(stored);
        });
        await Step("read", async () =>
        {
            var value = await client.Settings.Read("test/value");
            Expect(value.SequenceEqual(stored), "the value written");
            return Convert.ToHexString(value);
        });
        await Step("read, 2 bytes at most", async () =>
        {
            var value = await client.Settings.Read("test/value", 2);
            Expect(value.SequenceEqual(stored[..2]), "the first 2 bytes");
            return Convert.ToHexString(value);
        });
        await Step("read a name with no handler", async () =>
        {
            try
            {
                await client.Settings.Read("absent/value");
            }
            catch (McuMgrException ex) when (ex.Group == 3)
            {
                return $"refused with error {ex.Code} of the settings group";
            }

            throw new InvalidOperationException("expected an error");
        });
        await Step("save", async () =>
        {
            await client.Settings.Save();
            return "saved";
        });
        await Step("load", async () =>
        {
            await client.Settings.Write("test/value", new byte[] { 9 });
            await client.Settings.Load();
            var value = await client.Settings.Read("test/value");
            Expect(value.SequenceEqual(stored), "the saved value in place of the one written after it");
            return Convert.ToHexString(value);
        });
        await Step("commit", async () =>
        {
            await client.Settings.Commit();
            return "committed";
        });
        await Step("delete", async () =>
        {
            // The delete removes the stored value. A load then has nothing
            // to read, so the value written after the delete stays.
            await client.Settings.Delete("test/value");
            await client.Settings.Write("test/value", new byte[] { 9 });
            await client.Settings.Load();
            var value = await client.Settings.Read("test/value");
            Expect(value.SequenceEqual(new byte[] { 9 }), "the value written after the delete");
            return "deleted from storage";
        });
        await Step("save one name", async () =>
        {
            await client.Settings.Write("test/value", stored);
            await client.Settings.Save("test");
            return "saved";
        });

        output.WriteLine("-- File system");
        const string file = "/lfs1/check.bin";
        var content = new byte[5000];
        new Random(1).NextBytes(content);
        await Step("upload", async () =>
        {
            await client.FileSystem.Upload(file, content);
            return $"{content.Length} bytes to {file}";
        });
        await Step("length", async () =>
        {
            var length = await client.FileSystem.ReadLength(file);
            Expect(length == content.Length, "the length uploaded");
            return $"{length} bytes";
        });
        await Step("hash types", async () =>
        {
            var types = await client.FileSystem.ReadHashTypes();
            Expect(types.Any(t => t.Name == "sha256"), "sha256");
            return string.Join(", ", types.Select(t => $"{t.Name} ({(t.IsHash ? "hash" : "checksum")}, {t.Size} bytes)"));
        });
        await Step("hash, default type", async () =>
        {
            var hash = await client.FileSystem.ReadHash(file);
            return $"{hash.Type} of {hash.Length} bytes: {(hash.Checksum is { } c ? c.ToString("x8") : Convert.ToHexString(hash.Hash.Span))}";
        });
        await Step("hash, sha256", async () =>
        {
            var hash = await client.FileSystem.ReadHash(file, "sha256");
            Expect(hash.Hash.Span.SequenceEqual(SHA256.HashData(content)), "the SHA-256 of the content");
            return Convert.ToHexString(hash.Hash.Span);
        });
        await Step("hash, crc32", async () =>
        {
            var hash = await client.FileSystem.ReadHash(file, "crc32");
            Expect(hash.Checksum == Crc32.HashToUInt32(content), "the CRC-32 of the content");
            return hash.Checksum!.Value.ToString("x8");
        });
        await Step("hash, crc32 of a range", async () =>
        {
            var hash = await client.FileSystem.ReadHash(file, "crc32", 1000, 2000);
            Expect(hash.Checksum == Crc32.HashToUInt32(content.AsSpan(1000, 2000)), "the CRC-32 of the range");
            return $"{hash.Checksum!.Value:x8} of {hash.Length} bytes at {hash.Offset}";
        });
        await Step("download", async () =>
        {
            var downloaded = await client.FileSystem.Download(file);
            Expect(downloaded.SequenceEqual(content), "the content uploaded");
            return $"{downloaded.Length} bytes, equal to the upload";
        });
        await Step("close", async () =>
        {
            await client.FileSystem.Close();
            return "closed";
        });
        await Step("download a missing file", async () =>
        {
            try
            {
                await client.FileSystem.Download("/lfs1/absent.bin");
            }
            catch (McuMgrException ex)
            {
                return $"refused with error {ex.Code} of group {ex.Group?.ToString() ?? "none"}";
            }

            throw new InvalidOperationException("expected an error");
        });

        output.WriteLine("-- Shell");
        await Step("kernel version", async () =>
        {
            var result = await client.Shell.Execute(["kernel", "version"]);
            Expect(result.ReturnCode == 0 && result.Output.Contains("Zephyr", StringComparison.Ordinal), "return code 0 and the version");
            return $"{result.Output.Trim()} (return code {result.ReturnCode})";
        });
        await Step("a command the shell does not have", async () =>
        {
            var result = await client.Shell.Execute(["absent"]);
            Expect(result.ReturnCode != 0, "a return code other than 0");
            return $"{result.Output.Trim()} (return code {result.ReturnCode})";
        });

        output.WriteLine("-- Enumeration");
        await Step("count", async () => $"{await client.Enumeration.Count()} groups");
        await Step("list", async () =>
        {
            var list = await client.Enumeration.List();
            Expect(list.Contains(0) && list.Contains(1) && list.Contains(63), "groups 0, 1 and 63");
            return string.Join(", ", list);
        });
        await Step("details", async () =>
        {
            var details = await client.Enumeration.ReadDetails();
            Expect(details.Count > 0, "at least one group");
            return string.Join(", ", details.Select(d => $"{d.Group} {d.Name} ({d.Handlers})"));
        });
        await Step("details of groups 0 and 8", async () =>
        {
            var details = await client.Enumeration.ReadDetails([0, 8]);
            Expect(details.Count == 2, "two groups");
            return string.Join(", ", details.Select(d => $"{d.Group} {d.Name} ({d.Handlers})"));
        });

        output.WriteLine("-- Image");
        await Step("list", async () =>
        {
            var slots = await client.Image.List();
            Expect(slots.Any(s => s.Active), "an active image");
            return string.Join("; ", slots.Select(s => $"image {s.Image} slot {s.Slot} {s.Version} {Convert.ToHexString(s.Hash.Span)[..8]}{(s.Active ? " active" : "")}{(s.Confirmed ? " confirmed" : "")}{(s.Pending ? " pending" : "")}"));
        });
        await Step("slot information", async () =>
        {
            var slots = await client.Image.ReadSlotInformation();
            Expect(slots.Count == 2, "two slots");
            return string.Join("; ", slots.Select(s => $"image {s.Image} slot {s.Slot} {s.Size} bytes{(s.UploadImage is { } u ? $", upload image {u}" : "")}"));
        });
        await Step("erase", async () =>
        {
            await client.Image.Erase();
            return "erased the second slot";
        });

        output.WriteLine("-- Zephyr");
        await Step("erase storage", async () =>
        {
            await client.Zephyr.EraseStorage();
            return "erased";
        });

        // The erase leaves the mounted file system without its data. The
        // device mounts the partition again, and formats it, when it starts.
        await Step("reset", async () =>
        {
            var closed = transport.Connected.SkipWhile(connected => !connected).Where(connected => !connected).Take(1).Timeout(TimeSpan.FromSeconds(10)).Catch(Observable.Return(false)).ToTask();
            await client.Os.Reset();
            await closed;
            Expect(await client.Os.Echo("started") == "started", "an answer after the reset");
            return "the device answered after the reset";
        });
        await Step("settings after the erase", async () =>
        {
            var value = await client.Settings.Read("test/value");
            Expect(value.Length == 0, "an empty value");
            return "empty";
        });
        await Step("file after the erase", async () =>
        {
            try
            {
                await client.FileSystem.ReadLength(file);
            }
            catch (McuMgrException ex)
            {
                return $"refused with error {ex.Code} of group {ex.Group?.ToString() ?? "none"}";
            }

            throw new InvalidOperationException("expected an error");
        });

        if (imagePath is not null)
        {
            output.WriteLine("-- Firmware update");
            var image = McuMgrImage.Parse(File.ReadAllBytes(imagePath));
            await Step($"update to {image.Version}", async () =>
            {
                var started = DateTime.UtcNow;
                var last = (FirmwareUpdateStep?)null;
                await new FirmwareUpdater(transport).Update(image).Do(progress =>
                {
                    if (progress.Step != last)
                    {
                        last = progress.Step;
                        output.WriteLine($"      {progress.Step}");
                    }
                }).LastOrDefaultAsync();
                return $"{image.Data.Length} bytes in {(DateTime.UtcNow - started).TotalSeconds:F0} s";
            });
            await Step("list", async () =>
            {
                var active = (await client.Image.List()).First(s => s.Active);
                Expect(active.Version == image.Version && active.Confirmed, "the new image, confirmed");
                return $"{active.Version} active and confirmed";
            });
        }

        output.WriteLine(failures == 0 ? "All commands passed." : $"{failures} commands failed.");
        return failures;
    }
}
