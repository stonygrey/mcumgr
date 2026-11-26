// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using StonyGrey.McuMgr.Cli;

#if MACOS
// The macOS build calls CoreBluetooth, and .NET's bindings to Apple's
// frameworks are set up by this call. The program starts no application run
// loop, so macOS opens no window and shows no Dock icon for it.
AppKit.NSApplication.Init();

// Init installs a synchronization context that runs each continuation on the
// main run loop. This program has no run loop, so a continuation posted to
// it would never run.
SynchronizationContext.SetSynchronizationContext(null);

// The .NET runtime for macOS makes the application bundle the current
// directory. The shell's directory is put back, so that a relative path on
// the command line resolves against it.
if (Environment.GetEnvironmentVariable("PWD") is { } shellDirectory && Directory.Exists(shellDirectory))
{
    Directory.SetCurrentDirectory(shellDirectory);
}
#endif

return await Commands.Build().Parse(args).InvokeAsync();
