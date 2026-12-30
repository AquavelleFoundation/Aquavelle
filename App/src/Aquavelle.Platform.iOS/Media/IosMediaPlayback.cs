// SPDX-License-Identifier: MPL-2.0
using AVFoundation;
using AVKit;
using Aquavelle.Platform.Contracts.Media;
using Avalonia.Threading;
using CoreMedia;
using Foundation;
using UIKit;
using Aquavelle.UI.Platform;

namespace Aquavelle.Platform.iOS.Media;

public sealed class IosMediaPlayback : IMediaPlayback
{
    private AVPlayer? _player;
    private OwnedVideoController? _controller;
    private readonly NSObject _background;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private bool _disposed;
    public MediaPlaybackAvailability Availability => new(true, Aquavelle.UI.Localization.AppText.Get("ui.native.native.captions.are.supplied.through.the.hls.subtitle.renditions"));
    public IosMediaPlayback() => _background = UIApplication.Notifications.ObserveDidEnterBackground((_, _) => _player?.Pause());
    public async Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Source.Scheme != "https" || request.Source.UserInfo.Length != 0) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.native.use.an.approved.https.video.rendition"));
        await _operations.WaitAsync(cancellationToken);
        try
        {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await NativeHost.InvokeAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            await CloseCoreAsync();
            var root = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>()
                .SelectMany(scene => scene.Windows).FirstOrDefault(window => window.IsKeyWindow)?.RootViewController
                ?? throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.native.no.active.ios.window.can.present.video"));
            while (root.PresentedViewController is { } presented) root = presented;
            using var url = new NSUrl(request.Source.AbsoluteUri);
            _player = new AVPlayer(url);
            _controller = new OwnedVideoController(closed => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_controller, closed)) _ = CloseAsync(); })) { Player = _player, ShowsPlaybackControls = true, AllowsPictureInPicturePlayback = false, ModalPresentationStyle = UIModalPresentationStyle.FullScreen };
            try
            {
                if (request.ResumePosition > TimeSpan.Zero) await _player.SeekAsync(CMTime.FromSeconds(request.ResumePosition.TotalSeconds, 1000));
                await root.PresentViewControllerAsync(_controller, true);
                cancellationToken.ThrowIfCancellationRequested(); _player.Play();
            }
            catch { await CloseCoreAsync(); throw; }
        }, cancellationToken);
        }
        finally { _operations.Release(); }
    }
    public async Task PauseAsync(CancellationToken cancellationToken = default)
    { cancellationToken.ThrowIfCancellationRequested(); await Dispatcher.UIThread.InvokeAsync(() => _player?.Pause()); }
    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        await _operations.WaitAsync(cancellationToken);
        try { await NativeHost.InvokeAsync(CloseCoreAsync, cancellationToken); }
        finally { _operations.Release(); }
    }
    private async Task CloseCoreAsync()
    {
        var controller = _controller; var player = _player; _controller = null; _player = null;
        player?.Pause();
        try
        {
            if (controller?.PresentingViewController is not null) await controller.DismissViewControllerAsync(false);
        }
        finally
        {
            if (controller is not null) { controller.Player = null; controller.Dispose(); }
            player?.Dispose();
        }
    }
    public async ValueTask DisposeAsync() { if (_disposed) return; _disposed = true; await CloseAsync(); _background.Dispose(); }
}

[Register("AquavelleOwnedVideoController")]
internal sealed class OwnedVideoController(Action<OwnedVideoController> closed) : AVPlayerViewController
{
    public override void ViewDidDisappear(bool animated) { base.ViewDidDisappear(animated); closed(this); }
}
