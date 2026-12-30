// SPDX-License-Identifier: MPL-2.0
using Android.App;
using Android.Content;
using Aquavelle.Platform.Contracts.Media;

namespace Aquavelle.Platform.Android.Media;

public sealed class AndroidMediaPlayback(Func<Activity?> host) : IMediaPlayback
{
    private static readonly object Gate = new();
    private static PlaybackLaunch? _pending;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private bool _disposed;
    internal static WeakReference<VideoActivity>? Active;
    public MediaPlaybackAvailability Availability => new(true, null) { SupportsSidecarCaptions = true };
    public async Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsApprovedUri(request.Source) || request.Captions.Any(caption => !Uri.TryCreate(caption.Url, UriKind.Absolute, out var uri) || !IsApprovedUri(uri)))
            throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.native.native.playback.needs.approved.https.video.and.caption.renditions"));
        await _operations.WaitAsync(cancellationToken);
        PlaybackLaunch? launch = null;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await ClosePlayerAsync(cancellationToken);
            var activity = host() ?? throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.native.no.active.android.host.is.available"));
            if (activity.IsFinishing || activity.IsDestroyed) throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.native.the.android.host.is.closing"));
            launch = new(request, cancellationToken);
            lock (Gate) _pending = launch;
            var captured = launch;
            activity.RunOnUiThread(() =>
            {
                try
                {
                    if (captured.IsCancelled || cancellationToken.IsCancellationRequested) { captured.Ready.TrySetCanceled(); return; }
                    var intent = new Intent(activity, typeof(VideoActivity)); intent.PutExtra("ticket", captured.Ticket.ToString("D"));
                    activity.StartActivity(intent);
                }
                catch (Exception ex) { captured.Ready.TrySetException(ex); }
            });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await captured.Ready.Task.WaitAsync(timeout.Token);
        }
        catch
        {
            if (launch is not null)
            {
                launch.IsCancelled = true;
                // A timed-out launch cannot start later when Android delivers its activity callback.
                await OnPlayerAsync(player => { if (player.Ticket == launch.Ticket) player.Finish(); }, CancellationToken.None);
            }
            throw;
        }
        finally { lock (Gate) if (ReferenceEquals(_pending, launch)) _pending = null; _operations.Release(); }
    }
    private static bool IsApprovedUri(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;
    internal static PlaybackLaunch? Take(Guid ticket)
    {
        lock (Gate)
        {
            if (_pending is not { } pending || pending.Ticket != ticket) return null;
            _pending = null; return pending;
        }
    }
    private static Task OnPlayerAsync(Action<VideoActivity> action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var active = Active;
        if (active is null || !active.TryGetTarget(out var player) || player is null) return Task.CompletedTask;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.RunOnUiThread(() => { try { action(player); completion.TrySetResult(); } catch (Exception ex) { completion.TrySetException(ex); } });
        return completion.Task.WaitAsync(ct);
    }
    private static async Task ClosePlayerAsync(CancellationToken ct)
    {
        var active = Active;
        if (active is null || !active.TryGetTarget(out var player) || player is null) return;
        await OnPlayerAsync(item => item.Finish(), ct);
        await player.Closed.WaitAsync(TimeSpan.FromSeconds(30), ct);
    }
    public Task PauseAsync(CancellationToken cancellationToken = default) => OnPlayerAsync(player => player.PausePlayback(), cancellationToken);
    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        await _operations.WaitAsync(cancellationToken);
        try { await ClosePlayerAsync(cancellationToken); }
        finally { _operations.Release(); }
    }
    public async ValueTask DisposeAsync() { if (_disposed) return; _disposed = true; await CloseAsync(); }
    internal sealed class PlaybackLaunch(MediaPlaybackRequest request, CancellationToken cancellationToken)
    {
        public Guid Ticket { get; } = Guid.NewGuid();
        public MediaPlaybackRequest Request { get; } = request;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool IsCancelled;
    }
}
