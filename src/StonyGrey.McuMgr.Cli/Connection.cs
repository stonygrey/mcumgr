// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.CommandLine;
using System.Net;

using StonyGrey.McuMgr.Transports;
using StonyGrey.McuMgr.Core;

#if WINDOWS || MACOS
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;

using StonyGrey.McuMgr.Bluetooth;
#endif
using System.IO.Ports;

namespace StonyGrey.McuMgr.Cli;

/// <summary>
/// The options that name the device, which every command takes, and the
/// transport they select.
/// </summary>
internal static class Connection
{
    public static readonly Option<string?> Serial = new("--serial") { Description = "Serial port of the device, for example COM5 or /dev/ttyACM0.", Recursive = true };

    public static readonly Option<int> Baud = new("--baud") { Description = "Speed of the serial port.", DefaultValueFactory = _ => 115200, Recursive = true };

    public static readonly Option<bool> FlowControl = new("--rtscts") { Description = "Use RTS and CTS on the serial port. A Nordic development kit needs it for lines longer than 64 bytes.", Recursive = true };

    public static readonly Option<string?> Udp = new("--udp") { Description = "Address of the device, with an optional port: 192.0.2.1 or 192.0.2.1:1337.", Recursive = true };

    public static readonly Option<string?> Bluetooth = new("--bluetooth") { Description = "Name the device advertises, or its address. Windows and macOS builds only.", Recursive = true };

    public static readonly Option<int?> FrameLength = new("--frame-length") { Description = "The device's MCUmgr buffer size. The default is 256 for serial and 1024 for UDP. For Bluetooth, give it only for a device that joins a frame from several writes.", Recursive = true };

    /// <summary>Opens the transport the options name, and gives it to the session.</summary>
    public static async Task Open(IDeviceSession session, ParseResult options, CancellationToken cancellationToken)
    {
        var frameLength = options.GetValue(FrameLength);
        if (options.GetValue(Udp) is { } udp)
        {
            var parts = udp.Split(':');
            var transport = new UdpTransport(new IPEndPoint(IPAddress.Parse(parts[0]), parts.Length > 1 ? int.Parse(parts[1]) : UdpTransport.DefaultPort), frameLength ?? 1024);
            await session.Open(udp, transport);
            return;
        }

#if WINDOWS || MACOS
        if (options.GetValue(Bluetooth) is { } name)
        {
            var bluetooth = new McuMgrBluetooth();
            var device = await bluetooth.Scan()
                .FirstAsync(d => d.Name == name || string.Equals(d.Id, name, StringComparison.OrdinalIgnoreCase))
                .Timeout(TimeSpan.FromSeconds(30))
                .Catch<BluetoothDevice, TimeoutException>(_ => Observable.Throw<BluetoothDevice>(new TimeoutException($"No device named \"{name}\" advertised within 30 s.")))
                .ToTask(cancellationToken);
            var transport = await bluetooth.Connect(device, new BluetoothTransportOptions { MaxFrameLength = frameLength }, cancellationToken);
            await session.Open(name, transport);
            return;
        }
#endif

        if (options.GetValue(Serial) is { } portName)
        {
            var port = new SerialPort(portName, options.GetValue(Baud)) { ReadTimeout = SerialPort.InfiniteTimeout, Handshake = options.GetValue(FlowControl) ? Handshake.RequestToSend : Handshake.None };
            port.Open();
            port.DiscardInBuffer();
            await session.Open(portName, new StreamTransport(port.BaseStream, frameLength ?? 256), port);
            return;
        }

        await Task.CompletedTask;
        throw new ArgumentException("Name the device with --serial, --udp or --bluetooth.");
    }
}
