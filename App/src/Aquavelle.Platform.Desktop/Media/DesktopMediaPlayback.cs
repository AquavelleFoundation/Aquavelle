// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Application.Services;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Aquavelle.Platform.Desktop.Media;

/// <summary>Desktop composition; native player implementation stays outside public contracts.</summary>
public sealed class DesktopMediaPlayback : IMediaPlayback
{
    private readonly IMediaPlayback _player;
    public DesktopMediaPlayback(IMediaPlayback linuxExternalFallback, Func<Window?> owner, LocalStorageIdentity storage)
    {
        ArgumentNullException.ThrowIfNull(linuxExternalFallback);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(storage);
        if (OperatingSystem.IsMacOS()) _player = new MacMediaPlayback(owner);
#if WINDOWS
        else if (OperatingSystem.IsWindows()) _player = new WindowsMediaPlayback(owner, storage);
#endif
        else _player = linuxExternalFallback;
    }
    public MediaPlaybackAvailability Availability => _player.Availability;
    public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        return _player.OpenAsync(request, cancellationToken);
    }
    public Task PauseAsync(CancellationToken cancellationToken = default) => _player.PauseAsync(cancellationToken);
    public Task CloseAsync(CancellationToken cancellationToken = default) => _player.CloseAsync(cancellationToken);
    public ValueTask DisposeAsync() => _player.DisposeAsync();

    internal static void Validate(MediaPlaybackRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MediaId == Guid.Empty || !IsMediaUri(request.Source))
            throw new ArgumentException(AppText.Get("ui.media.desktop.authorized.source"), nameof(request));
        if (request.Captions.Any(caption => !Uri.TryCreate(caption.Url, UriKind.Absolute, out var uri) || !IsMediaUri(uri)))
            throw new ArgumentException(AppText.Get("ui.media.desktop.authorized.captions"), nameof(request));
    }
    private static bool IsMediaUri(Uri uri) => uri.IsAbsoluteUri &&
        (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback) &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;
}

internal static class PlayerDispatcher
{
    public static async Task RunAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Dispatcher.UIThread.CheckAccess()) await action();
        else
        {
            var task = await Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Normal, cancellationToken);
            await task.ConfigureAwait(false);
        }
    }
}
