// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts.Media;
using Avalonia.Threading;

namespace Aquavelle.UI.Platform;

/// <summary>Explicit Linux browser fallback; no claim of an embedded native Linux player.</summary>
public sealed class ExternalMediaPlayback : IMediaPlayback
{
    public MediaPlaybackAvailability Availability => new(true, Aquavelle.UI.Localization.AppText.Get("ui.on.linux.playback.opens.in.your.chosen.browser.close.it.there.when.finished"), true) { SupportsHls = false };
    public async Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Source.Scheme != "https" || request.Source.UserInfo.Length != 0) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.playback.needs.an.approved.https.rendition"));
        var launched = await NativeHost.InvokeAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Once the OS launch has entered, later cancellation cannot undo it.
            return await (NativeHost.TopLevel?.Launcher ?? throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.no.active.browser.launcher.is.available"))).LaunchUriAsync(request.Source);
        }, cancellationToken);
        if (!launched) throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.the.browser.could.not.open.this.video"));
    }
    public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
