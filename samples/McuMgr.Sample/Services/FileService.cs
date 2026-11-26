// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Sample.Services;

public sealed record PickedFile(string Name, byte[] Content);

/// <summary>The platform's file picker and share sheet.</summary>
public interface IFileService
{
    /// <summary>Returns the file the user chose, or null when the picker was dismissed.</summary>
    Task<PickedFile?> Pick();

    /// <summary>Writes the bytes to the application's cache and offers the file to other applications.</summary>
    Task Share(string name, byte[] content);
}

public sealed class FileService : IFileService
{
    public async Task<PickedFile?> Pick()
    {
        // The picker is a platform view, which is shown from the main thread.
        var result = await MainThread.InvokeOnMainThreadAsync(() => FilePicker.Default.PickAsync()).ConfigureAwait(false);
        if (result is null)
        {
            return null;
        }

        await using var stream = await result.OpenReadAsync().ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer).ConfigureAwait(false);
        return new PickedFile(result.FileName, buffer.ToArray());
    }

    public async Task Share(string name, byte[] content)
    {
        var path = Path.Combine(FileSystem.CacheDirectory, name);
        await File.WriteAllBytesAsync(path, content).ConfigureAwait(false);
        await MainThread.InvokeOnMainThreadAsync(() => Microsoft.Maui.ApplicationModel.DataTransfer.Share.Default.RequestAsync(new ShareFileRequest(name, new ShareFile(path)))).ConfigureAwait(false);
    }
}
