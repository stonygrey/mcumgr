// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

// Runs every command of StonyGrey.McuMgr against the test server in
// firmware/smp_server, and prints what the device returned.
//
//   McuMgr.Check --serial <port> [--rtscts] [--image <file>]
//   McuMgr.Check --udp <address>[:port] [--image <file>]
//   McuMgr.Check --bluetooth <name> [--frame-length <bytes>] [--image <file>]
//
// --bluetooth is in the macOS and Windows builds only. <name> is the name the device
// advertises, and --frame-length is the device's MCUmgr buffer size, for a
// device that joins a frame from several writes.
//
// With --image, the last step installs that image with FirmwareUpdater. The
// program exits with 1 if a command failed or returned an unexpected value.

using System.IO.Ports;
using System.Net;

using StonyGrey.McuMgr;
using StonyGrey.McuMgr.Check;
using StonyGrey.McuMgr.Transports;

#if WINDOWS || MACOS
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;

using StonyGrey.McuMgr.Bluetooth;
#endif

#if MACOS

// .NET's bindings to Apple's frameworks are set up by Init. It also installs
// a synchronization context that runs each continuation on the main run
// loop, which this program does not have.
AppKit.NSApplication.Init();
SynchronizationContext.SetSynchronizationContext(null);

// The .NET runtime for macOS makes the application bundle the current
// directory. The shell's directory is put back, so that a relative path on
// the command line resolves against it.
if (Environment.GetEnvironmentVariable("PWD") is { } shellDirectory && Directory.Exists(shellDirectory))
{
    Directory.SetCurrentDirectory(shellDirectory);
}
#endif

string? serial = null, udp = null, bluetoothName = null, imagePath = null;
var flowControl = false;
int? frameLength = null;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--serial": serial = args[++i]; break;
        case "--udp": udp = args[++i]; break;
        case "--bluetooth": bluetoothName = args[++i]; break;
        case "--frame-length": frameLength = int.Parse(args[++i]); break;
        case "--image": imagePath = args[++i]; break;
        case "--rtscts": flowControl = true; break;
    }
}

SerialPort? port = null;
IAsyncDisposable? connection = null;
IMcuMgrTransport transport;
if (serial is not null)
{
    port = new SerialPort(serial, 115200) { ReadTimeout = SerialPort.InfiniteTimeout, Handshake = flowControl ? Handshake.RequestToSend : Handshake.None };
    port.Open();
    port.DiscardInBuffer();
    transport = new StreamTransport(port.BaseStream, frameLength ?? 256);
}
else if (udp is not null)
{
    var parts = udp.Split(':');
    transport = new UdpTransport(new IPEndPoint(IPAddress.Parse(parts[0]), parts.Length > 1 ? int.Parse(parts[1]) : UdpTransport.DefaultPort), frameLength ?? 1024);
}
#if WINDOWS || MACOS
else if (bluetoothName is not null)
{
    var bluetooth = new McuMgrBluetooth();
    Console.WriteLine($"Scanning for \"{bluetoothName}\".");
    var device = await bluetooth.Scan().FirstAsync(d => d.Name == bluetoothName).Timeout(TimeSpan.FromSeconds(30)).ToTask();
    Console.WriteLine($"Found {device.Id} at {device.Rssi} dBm.");

    var opened = await bluetooth.Connect(device, new BluetoothTransportOptions { MaxFrameLength = frameLength });
    Console.WriteLine($"Connected. A frame is at most {opened.MaxFrameLength} bytes.");
    transport = opened;
    connection = opened;
}
#endif
else
{
    Console.Error.WriteLine("Usage: McuMgr.Check (--serial <port> [--rtscts] | --udp <address>[:port] | --bluetooth <name> [--frame-length <bytes>]) [--image <file>]");
    return 2;
}

var failures = await Checks.Run(transport, imagePath, Console.Out);
port?.Dispose();
if (connection is not null)
{
    await connection.DisposeAsync();
}

return failures == 0 ? 0 : 1;
