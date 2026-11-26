// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using Microsoft.FluentUI.AspNetCore.Components;

using ReactiveUI.Reactive.Builder;

using StonyGrey.McuMgr.Bluetooth;
using StonyGrey.McuMgr.Sample.Services;
using StonyGrey.McuMgr.Sample.ViewModels;
using StonyGrey.McuMgr.Core;

namespace StonyGrey.McuMgr.Sample;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        // ReactiveUI 24 is initialized before any of its types is used.
        RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();

        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        // The pages are Razor components, which a BlazorWebView draws. The
        // components run in this process and not as WebAssembly, so they
        // call the view models and the Bluetooth package directly.
        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddFluentUIComponents();

        // The session, the update, and the commands are the ones the
        // command-line tool uses. This application adds the scan and the pages.
        builder.Services.AddSingleton<IMcuMgrBluetooth, McuMgrBluetooth>();
        builder.Services.AddSingleton<IDeviceSession, DeviceSession>();
        builder.Services.AddSingleton<IFirmwareUpdateService, FirmwareUpdateService>();
        builder.Services.AddSingleton<IScanService, ScanService>();
        builder.Services.AddSingleton<IFileService, FileService>();

        builder.Services.AddSingleton<ScanViewModel>();
        builder.Services.AddSingleton<DeviceViewModel>();

        return builder.Build();
    }
}
