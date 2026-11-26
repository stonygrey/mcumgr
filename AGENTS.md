<!-- Copyright © 2026 Stony Grey LLC. SPDX-License-Identifier: MIT -->

# Instructions for AI agents

This repository is an MCUmgr client for .NET, in C#. `README.md` says which transports have run on a device. `src/StonyGrey.McuMgr` is the one NuGet package, `src/StonyGrey.McuMgr.Cli` is the `smith` tool, and each has a `README.md` with its usage. `src/StonyGrey.McuMgr.Core` has what the tool and the sample share, `samples/McuMgr.Sample` is the MAUI application, `tests/` has the unit tests and `McuMgr.Check`, `firmware/` has the test server, and `lib/` has the pack and publish scripts.

## Build and test

```bash
dotnet test tests/StonyGrey.McuMgr.Tests     # the unit tests, against FakeDevice
dotnet build McuMgr.slnx                     # every project
lib/pack-nuget                               # the package, into artifacts/
lib/publish-smith                            # the smith program for this system, into artifacts/
firmware/build 1.1.0                         # the test server and its update image, for BOARD
```

The build uses SDK 11.0.100 with the `ios`, `macos`, and `maui` workloads and Xcode 27.2. `StonyGrey.McuMgr` has a build for each Bluetooth platform, so a restore of it, or of any project that references it, fails without those workloads.

Run the unit tests after every change to `src/`. They need no device: `FakeDevice` implements `IMcuMgrTransport` and answers as Zephyr's MCUmgr and MCUboot do. A change to a command group or to `FirmwareUpdater` comes with a test against `FakeDevice`.

The Windows target of the libraries, `smith`, and `McuMgr.Check` compiles on macOS. The Windows target of `samples/McuMgr.Sample` builds on Windows only. The sample's Apple signing settings are in `samples/McuMgr.Sample/Directory.Build.local.props`, which `.gitignore` lists. Do not create or edit that file, and do not write a team ID or signing identity into a tracked file.

`firmware/build` builds `firmware/smp_server` with the nRF Connect SDK v3.4.0, which needs `nrfutil` and the SDK installed. `BOARD` selects the kit: `nrf52840dk/nrf52840` is the default and `nrf54l15dk/nrf54l15/cpuapp` is the other. Each board and version has its own directory, `firmware/build-<kit>-<version>`, and the image a client sends is copied to `firmware/images/`. MCUboot installs an image only if its version is higher than the installed one, so an update test needs a build with a higher version. The script's header has the options.

The projects are edited in Rider. Do not add Visual Studio or VS Code configuration, a `global.json`, or a `.sln` file.

## Commands to run only when the user asks

1. `tests/McuMgr.Check` erases the storage partition of the device it connects to and resets it.
2. `firmware/build --flash` writes MCUboot and the test server to the attached kit.
3. `lib/publish-nuget` pushes the package to nuget.org, where a version cannot be deleted or replaced. It reads the API key from `NUGET_API_KEY` or from `~/.nuget.org.api.key`. Do not read that file or print the key.
4. A pushed tag `v<version>` runs `.github/workflows/release.yml`, which publishes when the repository has the `NUGET_API_KEY` secret.

## Code

`StonyGrey.McuMgr` has the protocol at its root, with no platform code. Its only I/O is `IMcuMgrTransport.Exchange`, which is what allows `FakeDevice` to test it. A new transport implements `IMcuMgrTransport` and changes nothing else.

The Bluetooth code is in `src/StonyGrey.McuMgr/Bluetooth`. The project compiles each directory under `Bluetooth/Platforms/` for one target framework, and `Platforms/None` for `net10.0` and `net11.0`. Shared code goes outside `Platforms/`. A behaviour added on one platform is added on the others, or the package's README names the platform that lacks it.

`StonyGrey.McuMgr.Core` has the services that `smith` and the sample share. Each service has one responsibility and an interface, and is registered as a singleton (see `MauiProgram.cs`).

State that changes is an `IObservable<T>` from System.Reactive. Do not add C# events or callback parameters. ReactiveUI is in the sample's view models only. The sample's Razor components bind to a view model and contain no device logic.

Every source file starts with the copyright and SPDX header that the existing files have. A public member of `StonyGrey.McuMgr` has an XML documentation comment, because the package ships the generated `.xml` file.

Do not add a debug aid, a hidden input, or tolerant parsing to shipped code so that a test passes.

A change to the public API of `StonyGrey.McuMgr` changes a published package. Report it, and update the package's `README.md`.

## Packaging

`<Version>` in `Directory.Build.props` is the version of the package. `StonyGrey.McuMgr.Core` and `StonyGrey.McuMgr.Cli` are not packages. After a change to packaging or to `lib/publish-smith`, search the output in `artifacts/` for the home directory's name: unpack the package first.

## Documentation and comments

Every sentence states a fact about this system, with the real class, function, command, and file names. A design decision carries its reason. Scope is stated by saying what a component does not do. Prose is the default, and a list is for a true enumeration. Keep each comment as short as its facts allow.

Describe a mechanism literally: what is written where, and by which call. Do not give hardware agency or intent (a device does not "own" or "win" anything), and do not use figurative language.

`README.md` states which transports have run on a device. Change it only for a run that happened.
