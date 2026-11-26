// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using Android.App;
using Android.Content.PM;
using Android.OS;

namespace StonyGrey.McuMgr.Sample;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        // StonyGrey.McuMgr.Bluetooth does not ask for permissions. Android
        // 12 and later have two for Bluetooth, and earlier versions allow a
        // scan to an application that may read the location.
        string[] required = OperatingSystem.IsAndroidVersionAtLeast(31)
            ? [Android.Manifest.Permission.BluetoothScan, Android.Manifest.Permission.BluetoothConnect]
            : [Android.Manifest.Permission.AccessFineLocation];
        var missing = required.Where(p => CheckSelfPermission(p) != Permission.Granted).ToArray();
        if (missing.Length > 0)
        {
            RequestPermissions(missing, 1);
        }
    }
}
