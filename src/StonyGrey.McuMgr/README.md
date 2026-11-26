# StonyGrey.McuMgr

An MCUmgr client for .NET. MCUmgr is the device management protocol of
Zephyr and the nRF Connect SDK. A host uses it to update a device's
firmware and to read and change the device's state.

The library is written in C# and has no native code, so it runs on
Windows, macOS, Linux, Android, and iOS.

## Scope

The library implements the SMP protocol, version 2, and the eight command
groups Zephyr's MCUmgr serves:

| Group | Property | Commands |
|---|---|---|
| OS (0) | `Os` | Echo, task and memory pool statistics, date and time, reset, MCUmgr parameters, system information, bootloader information |
| Image (1) | `Image` | List, test, confirm, upload, erase, slot information |
| Statistics (2) | `Statistics` | List groups, read a group's counters |
| Settings (3) | `Settings` | Read, write, delete, commit, load, save |
| File system (8) | `FileSystem` | Download, upload, length, hash or checksum, hash types, close |
| Shell (9) | `Shell` | Execute a command |
| Enumeration (10) | `Enumeration` | Count, list, details |
| Zephyr (63) | `Zephyr` | Erase storage |

`McuMgrClient.Send` reaches any other group, such as a vendor's own.

The library does not implement the log, crash, run, and split groups. The
protocol reserves numbers for them and Apache Mynewt serves them, but
Zephyr does not. It does not implement SUIT.

## Transports

`IMcuMgrTransport` carries one frame to the device and returns the reply
frame. Three implementations are included:

- `StreamTransport` uses the SMP serial console framing over any `Stream`,
  such as `SerialPort.BaseStream`.
- `UdpTransport` sends each frame as one datagram.
- `BluetoothTransport` uses Zephyr's SMP service, on Android, iOS, macOS,
  and Windows. `McuMgrBluetooth.Connect` returns it.

Any other transport is an implementation of the interface.

## Commands

```csharp
using var port = new SerialPort("/dev/ttyACM0", 115200);
port.Open();

var client = new McuMgrClient(new StreamTransport(port.BaseStream, maxFrameLength: 384));

Console.WriteLine(await client.Os.Echo("hello"));
foreach (var slot in await client.Image.List())
{
    Console.WriteLine($"slot {slot.Slot}: {slot.Version} active={slot.Active}");
}

var log = await client.FileSystem.Download("/lfs/app.log");
```

A command the device answers with an error throws `McuMgrException`, which
carries the group that defines the error and the error's code.

## Firmware update

`FirmwareUpdater` installs a signed MCUboot image. It uploads the image to
the second slot, marks it for one trial start, resets the device, and
confirms the image after the device has answered a command while running
it. An image that is never confirmed is exchanged back at the device's next
reset.

```csharp
var image = McuMgrImage.Parse(File.ReadAllBytes("zephyr.signed.bin"));

await new FirmwareUpdater(transport)
    .Update(image)
    .Do(p => Console.WriteLine($"{p.Step} {p.BytesSent}/{p.ImageLength}"));
```

`Update` returns an observable sequence. The update starts when the
sequence is subscribed to and is cancelled when the subscription is
disposed. An upload that was interrupted continues from the offset the
device reports. `FirmwareNotInstalledException` means MCUboot did not
install the image, for example because its version was not higher than the
running one.

A device built for MCUboot's direct XIP mode has no test mark and no
confirmation. `Update` uploads the image and resets the device, and MCUboot
starts the image with the higher version. This has run against a simulated
device only.

After the reset, `Update` asks for the image list until the device answers,
for up to 2 minutes, because MCUboot exchanges the slots before the new
image starts.

A device with several images, such as an nRF5340 with one for each core,
takes a file for each image number. All of them are uploaded and marked
before the one reset. Zephyr leaves a slot it cannot read out of its image
list, and an image other than 0 whose running slot is not listed is not
checked after the reset and is not confirmed:

```csharp
await new FirmwareUpdater(transport).Update(new Dictionary<int, McuMgrImage>
{
    [0] = McuMgrImage.Parse(File.ReadAllBytes("app.signed.bin")),
    [1] = McuMgrImage.Parse(File.ReadAllBytes("net_core.signed.bin")),
});
```

The device resets during an update, so the transport must be able to reach
it again. `IMcuMgrTransport.Connected` reports the reset, and the next
`Exchange` connects again.

## Bluetooth

```csharp
using StonyGrey.McuMgr.Bluetooth;

var bluetooth = new McuMgrBluetooth();
var device = await bluetooth.Scan().FirstAsync(d => d.Name == "SMP Server 54L15");
await using var transport = await bluetooth.Connect(device);

var client = new McuMgrClient(transport);
```

`Scan` runs while its sequence is subscribed to, and each advertisement is
one item. `Connect` returns a connected transport. When the connection
closes, the next command opens it again, which is how the device is reached
after the reset of a firmware update.

The library does not ask for permissions. The application does that first:

- Android: `BLUETOOTH_SCAN` and `BLUETOOTH_CONNECT`, requested at run time.
  Android 11 and earlier need `ACCESS_FINE_LOCATION`.
- iOS and macOS: `NSBluetoothAlwaysUsageDescription` in `Info.plist`.
- Windows: the `bluetooth` device capability, for a packaged application.

A frame is one GATT write by default, which any device accepts. For a
device built with `CONFIG_MCUMGR_TRANSPORT_BT_REASSEMBLY`, set
`BluetoothTransportOptions.MaxFrameLength` to its
`CONFIG_MCUMGR_TRANSPORT_NETBUF_SIZE` for larger upload chunks.
