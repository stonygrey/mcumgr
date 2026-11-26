// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using Foundation;

namespace StonyGrey.McuMgr.Sample;

/// <summary>
/// iOS 27 and macOS 27 start only an application that has a scene delegate.
/// The scene manifest in Info.plist names this class, and MAUI's base class
/// creates the window.
/// </summary>
[Register("SceneDelegate")]
public class SceneDelegate : MauiUISceneDelegate
{
}
