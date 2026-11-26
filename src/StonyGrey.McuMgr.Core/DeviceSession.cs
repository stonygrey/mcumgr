// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Reactive.Subjects;

namespace StonyGrey.McuMgr.Core;

/// <summary>The device the program has a transport open to. <see cref="Name"/> is null when there is none.</summary>
public sealed record SessionState(string? Name, bool IsConnected)
{
    public static readonly SessionState Closed = new(null, false);
}

/// <summary>
/// The one transport of the program and its client. The user interface opens
/// the transport, because which transports exist depends on the platform, and
/// passes it here. The state is the sequence the service implements.
/// </summary>
public interface IDeviceSession : IObservable<SessionState>
{
    SessionState State { get; }

    IMcuMgrTransport? Transport { get; }

    McuMgrClient? Client { get; }

    /// <summary>Takes a transport, and closes the one before it. <paramref name="owner"/> is disposed when the session closes.</summary>
    Task Open(string name, IMcuMgrTransport transport, object? owner = null);

    Task Close();

    /// <summary>Runs a command against the device.</summary>
    Task<Report> Run(DeviceCommand command, Arguments arguments, CancellationToken cancellationToken = default);
}

public sealed class DeviceSession : IDeviceSession, IDisposable
{
    private readonly BehaviorSubject<SessionState> _state = new(SessionState.Closed);
    private object? _owner;
    private IDisposable? _connected;

    public SessionState State => _state.Value;

    public IMcuMgrTransport? Transport { get; private set; }

    public McuMgrClient? Client { get; private set; }

    public IDisposable Subscribe(IObserver<SessionState> observer) => _state.Subscribe(observer);

    public async Task Open(string name, IMcuMgrTransport transport, object? owner = null)
    {
        await Close().ConfigureAwait(false);
        Transport = transport;
        Client = new McuMgrClient(transport);
        _owner = owner ?? transport;
        _connected = transport.Connected.Subscribe(connected => _state.OnNext(new SessionState(name, connected)));
    }

    public async Task Close()
    {
        _connected?.Dispose();
        _connected = null;
        Transport = null;
        Client = null;
        var owner = _owner;
        _owner = null;
        switch (owner)
        {
            case IAsyncDisposable asyncDisposable:
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                break;
            case IDisposable disposable:
                disposable.Dispose();
                break;
        }

        _state.OnNext(SessionState.Closed);
    }

    public Task<Report> Run(DeviceCommand command, Arguments arguments, CancellationToken cancellationToken = default)
        => Client is { } client
            ? command.Run(client, arguments, cancellationToken)
            : Task.FromException<Report>(new InvalidOperationException("No device is connected."));

    public void Dispose() => _state.Dispose();
}
