// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive;
using System.Reactive.Concurrency;
using System.Reactive.Linq;

using ReactiveUI.Reactive;

using StonyGrey.McuMgr.Sample.Services;
using StonyGrey.McuMgr.Core;

namespace StonyGrey.McuMgr.Sample.ViewModels;

/// <summary>What the user has entered for one parameter: text, or a chosen file.</summary>
public sealed class ParameterInput(Parameter parameter) : ReactiveObject
{
    private string _text = string.Empty;
    private PickedFile? _file;

    public Parameter Parameter { get; } = parameter;

    public string Label => Parameter.Optional ? $"{Parameter.Name} (optional)" : Parameter.Name;

    public bool IsFile => Parameter.Kind == ParameterKind.InputFile;

    public string Text
    {
        get => _text;
        set => this.RaiseAndSetIfChanged(ref _text, value);
    }

    public PickedFile? File
    {
        get => _file;
        set
        {
            this.RaiseAndSetIfChanged(ref _file, value);
            this.RaisePropertyChanged(nameof(FileName));
        }
    }

    public string FileName => File?.Name ?? "No file chosen";
}

/// <summary>One command: the values of its parameters, and what the device returned.</summary>
public sealed class CommandViewModel : ReactiveObject
{
    private readonly IDeviceSession _session;
    private readonly IFileService _files;
    private bool _isRunning;
    private Report? _report;
    private string _status = string.Empty;

    public CommandViewModel(DeviceCommand command, IDeviceSession session, IFileService files)
    {
        Command = command;
        _session = session;
        _files = files;
        Inputs = [.. command.Parameters.Select(p => new ParameterInput(p))];

        Run = ReactiveCommand.CreateFromTask(Execute, outputScheduler: Ui.Scheduler);
        ChooseFile = ReactiveCommand.CreateFromTask<ParameterInput>(
            async input =>
            {
                var file = await _files.Pick().ConfigureAwait(false);
                Ui.Scheduler.Schedule(() => input.File = file ?? input.File);
            },
            outputScheduler: Ui.Scheduler);
        Save = ReactiveCommand.CreateFromTask(
            () => _files.Share(Report!.FileName ?? "download.bin", Report.File!),
            this.WhenAnyValue(x => x.Report).Select(r => r?.File is not null).ObserveOn(Ui.Scheduler),
            Ui.Scheduler);
        Ui.Bind(Run.IsExecuting, running => IsRunning = running);
    }

    public DeviceCommand Command { get; }

    public string Title => $"{Command.Group} {Command.Name}";

    public IReadOnlyList<ParameterInput> Inputs { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set => this.RaiseAndSetIfChanged(ref _isRunning, value);
    }

    /// <summary>What the last run returned. The page draws its table.</summary>
    public Report? Report
    {
        get => _report;
        private set
        {
            this.RaiseAndSetIfChanged(ref _report, value);
            this.RaisePropertyChanged(nameof(HasFile));
        }
    }

    /// <summary>True when the last run returned a file, which the user can then save.</summary>
    public bool HasFile => Report?.File is not null;

    /// <summary>The text of the last report, or why the last run failed.</summary>
    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    public ReactiveCommand<Unit, Unit> Run { get; }

    public ReactiveCommand<ParameterInput, Unit> ChooseFile { get; }

    public ReactiveCommand<Unit, Unit> Save { get; }

    private async Task Execute()
    {
        Report? report = null;
        string status;
        try
        {
            var values = new Dictionary<string, object>();
            foreach (var input in Inputs)
            {
                if (input.IsFile && input.File is { } file)
                {
                    values[input.Parameter.Name] = file.Content;
                }
                else if (!input.IsFile && input.Text.Trim() is { Length: > 0 } typed)
                {
                    values[input.Parameter.Name] = Arguments.Convert(input.Parameter, typed);
                }
                else if (!input.Parameter.Optional)
                {
                    throw new ArgumentException($"Enter a value for {input.Parameter.Name}.");
                }
            }

            report = await _session.Run(Command, new Arguments(values)).ConfigureAwait(false);
            status = report.Text ?? string.Empty;
        }
        catch (Exception ex) when (ex is McuMgrException or IOException or TimeoutException or ArgumentException or InvalidOperationException or FormatException)
        {
            status = ex.Message;
        }

        Ui.Scheduler.Schedule(() =>
        {
            Report = report;
            Status = status;
        });
    }
}
