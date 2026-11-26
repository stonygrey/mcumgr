// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.CommandLine;
using System.Reactive.Linq;

using Spectre.Console;

using StonyGrey.McuMgr.Core;

#if WINDOWS || MACOS
using StonyGrey.McuMgr.Bluetooth;
#endif

namespace StonyGrey.McuMgr.Cli;

/// <summary>
/// The command tree of <c>smith</c>. The device commands come from
/// <see cref="DeviceCommands.All"/>, one subcommand for each, under the name
/// of its group. The update and the Bluetooth scan are defined here.
/// </summary>
internal static class Commands
{
    private static readonly Option<FileInfo?> Output = new("--output") { Description = "Where to save the file a command returns. The default is the file's own name, in the current directory." };

    public static RootCommand Build()
    {
        var root = new RootCommand("MCUmgr commands and firmware update for Zephyr devices.")
        {
            Connection.Serial, Connection.Baud, Connection.FlowControl, Connection.Udp, Connection.Bluetooth, Connection.FrameLength,
        };

        foreach (var group in DeviceCommands.All.GroupBy(c => c.Group))
        {
            var parent = new Command(group.Key, $"The {group.Key} commands.");
            foreach (var command in group)
            {
                parent.Add(Device(command));
            }

            root.Add(parent);
        }

        root.Add(Update());
#if WINDOWS || MACOS
        root.Add(Scan());
#endif
        return root;
    }

    /// <summary>The subcommand of one device command: an argument for each parameter, in order.</summary>
    private static Command Device(DeviceCommand definition)
    {
        var command = new Command(definition.Name, definition.Description) { Output };
        var arguments = new List<(Parameter Parameter, Argument Argument)>();
        foreach (var parameter in definition.Parameters)
        {
            Argument argument = parameter.Kind switch
            {
                ParameterKind.Words => new Argument<string[]>(parameter.Name) { Description = parameter.Description, Arity = ArgumentArity.OneOrMore },
                ParameterKind.InputFile => new Argument<FileInfo>(parameter.Name) { Description = parameter.Description },
                _ => new Argument<string?>(parameter.Name) { Description = parameter.Description, Arity = parameter.Optional ? ArgumentArity.ZeroOrOne : ArgumentArity.ExactlyOne },
            };
            arguments.Add((parameter, argument));
            command.Add(argument);
        }

        command.SetAction((parseResult, cancellationToken) => Guard(async () =>
        {
            var values = new Dictionary<string, object>();
            foreach (var (parameter, argument) in arguments)
            {
                switch (argument)
                {
                    case Argument<string[]> words:
                        values[parameter.Name] = parseResult.GetValue(words)!;
                        break;
                    case Argument<FileInfo> file:
                        values[parameter.Name] = await File.ReadAllBytesAsync(parseResult.GetValue(file)!.FullName, cancellationToken);
                        break;
                    case Argument<string?> text when parseResult.GetValue(text) is { } typed:
                        values[parameter.Name] = Arguments.Convert(parameter, typed);
                        break;
                }
            }

            using var session = new DeviceSession();
            await Connection.Open(session, parseResult, cancellationToken);
            try
            {
                Print(await session.Run(definition, new Arguments(values), cancellationToken), parseResult.GetValue(Output));
            }
            finally
            {
                await session.Close();
            }
        }));
        return command;
    }

    private static void Print(Report report, FileInfo? output)
    {
        if (report is { Columns: { } columns, Rows: { } rows })
        {
            var table = new Table().Border(TableBorder.Rounded);
            foreach (var column in columns)
            {
                table.AddColumn(column);
            }

            foreach (var row in rows)
            {
                table.AddRow(row.Select(Markup.Escape).ToArray());
            }

            AnsiConsole.Write(table);
        }

        if (report.File is { } content)
        {
            var path = output?.FullName ?? Path.GetFullPath(report.FileName ?? "download.bin");
            File.WriteAllBytes(path, content);
            AnsiConsole.WriteLine($"Saved {path}");
        }

        if (report.Text is { } text)
        {
            AnsiConsole.WriteLine(text);
        }
    }

    private static Command Update()
    {
        var file = new Argument<FileInfo>("file") { Description = "A signed MCUboot image, such as zephyr.signed.bin." };
        var more = new Option<string[]>("--image") { Description = "A further image for a device with several, as number=file: --image 1=net_core.signed.bin." };
        var command = new Command("update", "Installs an image: upload, trial start, reset, and confirm.") { file, more };
        command.SetAction((parseResult, cancellationToken) => Guard(async () =>
        {
            var images = new Dictionary<int, McuMgrImage> { [0] = McuMgrImage.Parse(File.ReadAllBytes(parseResult.GetValue(file)!.FullName)) };
            foreach (var entry in parseResult.GetValue(more) ?? [])
            {
                var parts = entry.Split('=', 2);
                images[int.Parse(parts[0])] = McuMgrImage.Parse(File.ReadAllBytes(parts[1]));
            }

            using var session = new DeviceSession();
            await Connection.Open(session, parseResult, cancellationToken);
            using var updates = new FirmwareUpdateService(session);
            using var cancelled = cancellationToken.Register(updates.Cancel);
            try
            {
                await AnsiConsole.Progress()
                    .Columns(new TaskDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn(), new ElapsedTimeColumn())
                    .StartAsync(async (ProgressContext context) =>
                    {
                        var bars = images.ToDictionary(i => i.Key, i => context.AddTask($"Image {i.Key}, version {i.Value.Version}", maxValue: i.Value.Data.Length));
                        using var shown = updates.Subscribe(state =>
                        {
                            if (state.Progress is not { } progress)
                            {
                                return;
                            }

                            var bar = bars[progress.Image];
                            bar.Description = $"Image {progress.Image}, version {images[progress.Image].Version}: {progress.Step.ToString().ToLowerInvariant()}";
                            if (progress.Step == FirmwareUpdateStep.Uploading)
                            {
                                bar.Value = progress.BytesSent;
                            }
                        });
                        await updates.Update(images);
                    });
            }
            finally
            {
                await session.Close();
            }

            if (updates.State.Error is { } error)
            {
                throw new InvalidOperationException(error);
            }

            AnsiConsole.WriteLine($"The device is running the image and has confirmed it. The update took {updates.State.Elapsed.TotalSeconds:F0} s.");
        }));
        return command;
    }

#if WINDOWS || MACOS
    private static Command Scan()
    {
        var seconds = new Option<int>("--seconds") { Description = "How long to scan.", DefaultValueFactory = _ => 5 };
        var all = new Option<bool>("--all") { Description = "Also list devices that do not advertise the SMP service." };
        var scan = new Command("scan", "Lists the Bluetooth devices that advertise the SMP service.") { seconds, all };
        scan.SetAction((parseResult, cancellationToken) => Guard(async () =>
        {
            var found = new Dictionary<string, BluetoothDevice>();

            // A scan fails when Bluetooth is off, at its start or later. A
            // failure with no handler would end the program with a stack
            // trace, from whichever thread the platform reports it on.
            var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (new McuMgrBluetooth().Scan(!parseResult.GetValue(all)).Subscribe(
                device =>
                {
                    lock (found)
                    {
                        found[device.Id] = device;
                    }
                },
                error => failed.TrySetException(error)))
            {
                await await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(parseResult.GetValue(seconds)), cancellationToken), failed.Task);
            }

            Print(Report.Table(["Name", "Id", "Signal"], found.Values.OrderByDescending(d => d.Rssi).Select(d => (IReadOnlyList<string>)[d.Name, d.Id, $"{d.Rssi} dBm"])), null);
        }));
        return scan;
    }
#endif

    /// <summary>Runs a command and prints a failure as one line. Returns the process exit code.</summary>
    private static async Task<int> Guard(Func<Task> run)
    {
        try
        {
            await run();
            return 0;
        }
        catch (Exception ex) when (ex is McuMgrException or IOException or TimeoutException or ArgumentException or InvalidOperationException or FormatException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            AnsiConsole.MarkupLineInterpolated($"[red]{ex.Message}[/]");
            return 1;
        }
    }
}
