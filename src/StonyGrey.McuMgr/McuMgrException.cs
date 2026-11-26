// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr;

/// <summary>
/// The device answered a command with an error. <see cref="Group"/> is the
/// command group that defines <see cref="Code"/>, or null when the code is one
/// of MCUmgr's general codes.
/// </summary>
public sealed class McuMgrException : Exception
{
    /// <summary>Image group: the device is running a version that is not lower than the image sent.</summary>
    public const int ImageCurrentVersionIsNewer = 27;

    public McuMgrException(int? group, int code)
        : base(Describe(group, code))
    {
        Group = group;
        Code = code;
    }

    public McuMgrException(string message)
        : base(message)
    {
    }

    public int? Group { get; }

    public int Code { get; }

    private static string Describe(int? group, int code)
        => group == SmpFrame.ImageGroup && code == ImageCurrentVersionIsNewer
            ? "The device is running a version that is not lower than the image."
            : group is null ? $"The device returned MCUmgr error {code}." : $"The device returned error {code} of MCUmgr group {group}.";
}
