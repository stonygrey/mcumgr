// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using Microsoft.AspNetCore.Components.WebView.Maui;

using StonyGrey.McuMgr.Sample.Components;

namespace StonyGrey.McuMgr.Sample;

/// <summary>One window, whose content is a web view that draws the Razor components under <c>Components</c>.</summary>
public sealed class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var view = new BlazorWebView { HostPage = "wwwroot/index.html" };
        view.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(Routes) });
        return new Window(new ContentPage { Content = view }) { Title = "McuMgr Sample" };
    }
}
