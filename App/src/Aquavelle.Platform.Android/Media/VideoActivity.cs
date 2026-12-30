// SPDX-License-Identifier: MPL-2.0
using Android.App;
using Android.OS;
using Android.Widget;
using AndroidX.Media3.Common;
using AndroidX.Media3.ExoPlayer;
using AndroidX.Media3.UI;

namespace Aquavelle.Platform.Android.Media;

/// <summary>Owned Media3 screen with OS media controls; no model, browser or bundled codec stack.</summary>
[Activity(Label = "Aquavelle", Exported = false)]
public sealed class VideoActivity : Activity
{
    private IExoPlayer? _player;
    private PlayerView? _view;
    private CancellationTokenRegistration _cancel;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Guid Ticket { get; private set; }
    internal Task Closed => _closed.Task;
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Title = Aquavelle.UI.Localization.AppText.Get("ui.native.aquavelle.video");
        if (!Guid.TryParse(Intent?.GetStringExtra("ticket"), out var ticket)) { Finish(); return; }
        var launch = AndroidMediaPlayback.Take(ticket);
        if (launch is null || launch.IsCancelled || launch.CancellationToken.IsCancellationRequested) { Finish(); return; }
        Ticket = ticket; var request = launch.Request; var ready = launch.Ready;
        AndroidMediaPlayback.Active = new(this);
        _cancel = launch.CancellationToken.Register(() => RunOnUiThread(Finish));
        try
        {
            _player = new ExoPlayerBuilder(this).Build() ?? throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.native.the.native.player.could.not.be.created"));
            _view = new PlayerView(this) { Player = _player, UseController = true };
            var layout = new LinearLayout(this) { Orientation = Orientation.Vertical };
            var close = new Button(this) { Text = Aquavelle.UI.Localization.AppText.Get("ui.native.close.video"), ContentDescription = Aquavelle.UI.Localization.AppText.Get("ui.native.close.video") };
            close.Click += (_, _) => Finish(); layout.AddView(close, new LinearLayout.LayoutParams(-1, -2));
            layout.AddView(_view, new LinearLayout.LayoutParams(-1, 0, 1)); SetContentView(layout);
            using var builder = new MediaItem.Builder();
            builder.SetUri(request.Source.AbsoluteUri); builder.SetMimeType(request.ContentType);
            var captions = new List<MediaItem.SubtitleConfiguration>();
            foreach (var caption in request.Captions)
            {
                using var uri = global::Android.Net.Uri.Parse(caption.Url)
                    ?? throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.native.native.playback.needs.approved.https.video.and.caption.renditions"));
                using var subtitleBuilder = new MediaItem.SubtitleConfiguration.Builder(uri);
                subtitleBuilder.SetMimeType("text/vtt"); subtitleBuilder.SetLanguage(caption.Language);
                subtitleBuilder.SetLabel(caption.Language + " · " + caption.Quality);
                captions.Add(subtitleBuilder.Build()
                    ?? throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.native.the.native.player.could.not.be.created")));
            }
            if (captions.Count > 0) builder.SetSubtitleConfigurations(captions);
            var media = builder.Build()
                ?? throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.native.the.native.player.could.not.be.created"));
            _player.SetMediaItem(media); _player.Prepare();
            if (request.ResumePosition > TimeSpan.Zero) _player.SeekTo((long)request.ResumePosition.TotalMilliseconds);
            if (launch.IsCancelled || launch.CancellationToken.IsCancellationRequested) { ready.TrySetCanceled(); Finish(); return; }
            _player.Play(); ready.TrySetResult();
        }
        catch (Exception ex) { ready.TrySetException(ex); Finish(); }
    }
    internal void PausePlayback() => _player?.Pause();
    protected override void OnPause() { PausePlayback(); base.OnPause(); }
    protected override void OnDestroy()
    {
        if (AndroidMediaPlayback.Active?.TryGetTarget(out var active) == true && ReferenceEquals(active, this)) AndroidMediaPlayback.Active = null;
        if (_view is not null) _view.Player = null;
        _player?.Release(); _player?.Dispose(); _player = null; _view?.Dispose(); _view = null;
        _cancel.Dispose(); _closed.TrySetResult();
        base.OnDestroy();
    }
}
