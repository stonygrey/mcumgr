// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Security.Cryptography;

using StonyGrey.McuMgr.Groups;

namespace StonyGrey.McuMgr;

public enum FirmwareUpdateStep
{
    Checking,
    Uploading,
    Testing,
    Resetting,
    Confirming,
}

/// <summary>
/// The step an update has reached. <see cref="BytesSent"/> advances during
/// <see cref="FirmwareUpdateStep.Uploading"/>, and <see cref="Image"/> is the
/// number of the image being uploaded, tested or confirmed.
/// </summary>
public sealed record FirmwareUpdateProgress(FirmwareUpdateStep Step, int BytesSent, int ImageLength, int Image = 0);

/// <summary>MCUboot did not install the image: after the reset the device is running <see cref="RunningVersion"/>.</summary>
public sealed class FirmwareNotInstalledException : Exception
{
    public FirmwareNotInstalledException(string runningVersion)
        : base($"The device did not install the image. It is running {runningVersion}.")
    {
        RunningVersion = runningVersion;
    }

    public string RunningVersion { get; }
}

/// <summary>
/// Installs a signed image on a device that runs MCUboot and MCUmgr. The image
/// is uploaded to the second slot and marked for one trial start. The device
/// is reset, and MCUboot exchanges the slots. The image is confirmed only
/// after the device has answered a command while running it. An image that is
/// never confirmed is exchanged back at the device's next reset.
///
/// An upload that was interrupted continues from the offset the device
/// reports. An image that is already in the second slot is not sent again.
///
/// A device built for MCUboot's direct XIP mode has no test mark and no
/// confirmation. The image is uploaded, the device is reset, and MCUboot
/// starts the image with the higher version.
///
/// A device with several images, such as an nRF5340 with one for each core,
/// takes one file for each image number. All of them are uploaded and marked
/// before the one reset, so that MCUboot exchanges them together.
/// </summary>
public sealed class FirmwareUpdater
{
    /// <summary>How many times one upload chunk is sent again after the transport fails.</summary>
    private const int ChunkAttempts = 3;

    /// <summary>
    /// How long to wait for the connection to close after the device has
    /// acknowledged the reset command. The update goes on when it has passed,
    /// because a transport may not report the closure.
    /// </summary>
    private static readonly TimeSpan ResetWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long after the reset to go on asking for the image list. MCUboot
    /// exchanges the slots before the new image answers, and a serial or UDP
    /// request that arrives before then gets no reply.
    /// </summary>
    private static readonly TimeSpan RestartWait = TimeSpan.FromSeconds(120);

    /// <summary>The pause before the image list is asked for again.</summary>
    private static readonly TimeSpan RestartInterval = TimeSpan.FromSeconds(1);

    /// <summary>MCUmgr's general code for a command the device was built without.</summary>
    private const int NotSupported = 8;

    private readonly IMcuMgrTransport _transport;
    private readonly McuMgrClient _client;

    public FirmwareUpdater(IMcuMgrTransport transport)
    {
        _transport = transport;
        _client = new McuMgrClient(transport);
    }

    /// <summary>
    /// The update, which starts when the sequence is subscribed to and is
    /// cancelled when the subscription is disposed. The sequence completes
    /// when the device is running the image and has confirmed it.
    /// </summary>
    public IObservable<FirmwareUpdateProgress> Update(McuMgrImage image)
        => Update(new Dictionary<int, McuMgrImage> { [0] = image });

    /// <summary>
    /// The update of a device with several images. The key of each entry is
    /// the image number: on an nRF5340, 0 is the application core and 1 is
    /// the network core. Zephyr leaves a slot it cannot read out of its image
    /// list. An image other than 0 whose running slot is not in the list is
    /// uploaded and marked, but it is not checked after the reset and is not
    /// confirmed.
    /// </summary>
    public IObservable<FirmwareUpdateProgress> Update(IReadOnlyDictionary<int, McuMgrImage> images)
        => Observable.Create<FirmwareUpdateProgress>((observer, cancellationToken) => Run(images, observer, cancellationToken));

    private async Task Run(IReadOnlyDictionary<int, McuMgrImage> images, IObserver<FirmwareUpdateProgress> observer, CancellationToken cancellationToken)
    {
        void Report(FirmwareUpdateStep step, int number, int sent = 0)
            => observer.OnNext(new FirmwareUpdateProgress(step, sent, images[number].Data.Length, number));

        var first = images.Keys.Min();
        Report(FirmwareUpdateStep.Checking, first);
        var slots = await _client.Image.List(cancellationToken).ConfigureAwait(false);

        // The images the reset has to install: those the device is not running.
        var installing = new List<int>();
        foreach (var (number, image) in images.OrderBy(entry => entry.Key))
        {
            if (Active(slots, number) is { } running && Same(running.Hash, image.Hash))
            {
                continue;
            }

            var stored = slots.FirstOrDefault(s => s.Image == number && !s.Active && Same(s.Hash, image.Hash));
            if (stored is null)
            {
                await Upload(number, image, Report, cancellationToken).ConfigureAwait(false);
            }

            if (stored is not { Pending: true })
            {
                Report(FirmwareUpdateStep.Testing, number);
                try
                {
                    await _client.Image.Test(image.Hash, cancellationToken).ConfigureAwait(false);
                }
                catch (McuMgrException ex) when (ex.Group is null && ex.Code == NotSupported)
                {
                    // Zephyr has no image state write when it is built for
                    // MCUboot's direct XIP, RAM load, or firmware updater
                    // mode. In direct XIP mode MCUboot starts the image with
                    // the higher version at the reset, with no test mark.
                }
            }

            installing.Add(number);
        }

        if (installing.Count > 0)
        {
            Report(FirmwareUpdateStep.Resetting, installing[0]);
            // The transport may have no connection open at this point, and
            // opens one to send the command. The closure to wait for is the
            // one that follows an open connection.
            var closed = _transport.Connected.SkipWhile(connected => !connected).Where(connected => !connected).Take(1).Timeout(ResetWait).Catch(Observable.Return(false)).ToTask(cancellationToken);
            await _client.Os.Reset(cancellationToken: cancellationToken).ConfigureAwait(false);
            await closed.ConfigureAwait(false);

            slots = await ListAfterReset(cancellationToken).ConfigureAwait(false);
            foreach (var number in installing)
            {
                // An image that runs on another core is not in the list as an
                // active image, and so cannot be checked here.
                if (Active(slots, number) is { } running && !Same(running.Hash, images[number].Hash))
                {
                    throw new FirmwareNotInstalledException(running.Version);
                }
            }
        }

        foreach (var number in images.Keys.Order())
        {
            if (Active(slots, number) is not { Confirmed: false })
            {
                continue;
            }

            // A confirm with no hash applies to the image that answers the
            // command, which is image 0.
            Report(FirmwareUpdateStep.Confirming, number);
            slots = number == 0
                ? await _client.Image.Confirm(cancellationToken: cancellationToken).ConfigureAwait(false)
                : await _client.Image.Confirm(images[number].Hash, cancellationToken).ConfigureAwait(false);
            if (Active(slots, number) is { Confirmed: false })
            {
                throw new McuMgrException("The device did not confirm the image.");
            }
        }
    }

    private async Task Upload(int number, McuMgrImage image, Action<FirmwareUpdateStep, int, int> report, CancellationToken cancellationToken)
    {
        var data = image.Data;
        var sha = SHA256.HashData(data.Span);

        // A frame must fit the transport and the device's MCUmgr buffer.
        var frameLength = _transport.MaxFrameLength;
        try
        {
            var parameters = await _client.Os.ReadParameters(cancellationToken).ConfigureAwait(false);
            if (parameters.BufferSize > 0)
            {
                frameLength = Math.Min(frameLength, parameters.BufferSize);
            }
        }
        catch (McuMgrException)
        {
            // A device built without the parameters command is sent frames of
            // the transport's length.
        }

        var chunkLength = frameLength - ImageGroup.UploadOverhead(data.Length, number);
        if (chunkLength <= 0)
        {
            throw new McuMgrException($"A frame of {frameLength} bytes cannot carry an upload chunk.");
        }

        var offset = 0;
        report(FirmwareUpdateStep.Uploading, number, 0);
        while (offset < data.Length)
        {
            var chunk = data.Slice(offset, Math.Min(chunkLength, data.Length - offset));
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    // The device answers with the offset it expects next. After
                    // an interrupted upload of the same image, its answer to
                    // the first chunk is the offset it had reached.
                    offset = await _client.Image.UploadChunk(chunk, offset, data.Length, sha, number, cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (ex is not McuMgrException and not OperationCanceledException && attempt < ChunkAttempts)
                {
                    // The transport failed. The chunk is sent again, on a new
                    // connection if the old one closed.
                }
            }

            report(FirmwareUpdateStep.Uploading, number, Math.Min(offset, data.Length));
        }
    }

    /// <summary>
    /// The image list, which is the first command the new image answers. The
    /// transport connects again for it. A request the transport fails is sent
    /// again until <see cref="RestartWait"/> has passed.
    /// </summary>
    private async Task<IReadOnlyList<ImageSlot>> ListAfterReset(CancellationToken cancellationToken)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return await _client.Image.List(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not McuMgrException and not OperationCanceledException && waited.Elapsed < RestartWait)
            {
                await Task.Delay(RestartInterval, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The slot the device is running image <paramref name="number"/> from.
    /// Image 0 answers the command, so a list without it is an error.
    /// </summary>
    private static ImageSlot? Active(IReadOnlyList<ImageSlot> slots, int number)
        => slots.FirstOrDefault(s => s.Image == number && s.Active)
            ?? (number == 0 ? throw new McuMgrException("The device's image list has no active image.") : null);

    private static bool Same(ReadOnlyMemory<byte> a, ReadOnlyMemory<byte> b) => a.Span.SequenceEqual(b.Span);
}
