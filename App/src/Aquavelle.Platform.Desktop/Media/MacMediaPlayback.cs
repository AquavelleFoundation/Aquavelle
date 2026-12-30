// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Aquavelle.Platform.Desktop.Media;

/// <summary>AVPlayerView in a dedicated native region, with AVKit's own accessible controls.</summary>
internal sealed class MacMediaPlayback(Func<Window?> owner) : IMediaPlayback
{
    private Window? _window;
    private MacPlayerHost? _host;
    private bool _disposed;
    private bool _available = true;
    public MediaPlaybackAvailability Availability => new(_available,
        _available ? null : AppText.Get("ui.media.macos.open.failed"));

    public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) =>
        PlayerDispatcher.RunAsync(() =>
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (request.ContentType.ToLowerInvariant() is not ("video/mp4" or "application/vnd.apple.mpegurl" or "application/x-mpegurl"))
                throw new NotSupportedException(AppText.Get("ui.media.macos.rendition"));
            CloseCore();
            try
            {
                _host = new MacPlayerHost(request);
                _window = new Window { Title = AppText.Get("ui.media.desktop.window.title"), Width = 960, Height = 600,
                    MinWidth = 360, MinHeight = 240, Content = _host };
                var window = _window;
                window.Deactivated += (_, _) => _host?.Pause();
                window.Closed += (_, _) =>
                {
                    if (!ReferenceEquals(window, _window)) return;
                    _host?.ReleasePlayer(); _host = null; _window = null;
                };
                if (owner() is { } parent) window.Show(parent); else window.Show();
                // User invoked Open; a remounted native view never starts by itself.
                _host.Play();
                _available = true;
            }
            catch
            {
                CloseCore();
                _available = false;
                throw;
            }
            return Task.CompletedTask;
        }, cancellationToken);
    public Task PauseAsync(CancellationToken cancellationToken = default) => PlayerDispatcher.RunAsync(() =>
    { _host?.Pause(); return Task.CompletedTask; }, cancellationToken);
    public Task CloseAsync(CancellationToken cancellationToken = default) => PlayerDispatcher.RunAsync(() =>
    { CloseCore(); return Task.CompletedTask; }, cancellationToken);
    private void CloseCore()
    {
        _host?.ReleasePlayer();
        var window = _window; _window = null; _host = null;
        window?.Close();
    }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await CloseAsync();
    }

    private sealed class MacPlayerHost(MediaPlaybackRequest request) : NativeControlHost
    {
        private nint _view;
        private nint _player;
        private bool _playRequested;
        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            NativeAvKit.EnsureLoaded();
            var pool = NativeAvKit.Send(NativeAvKit.Send(NativeAvKit.Class("NSAutoreleasePool"), "alloc"), "init");
            try
            {
                _view = NativeAvKit.InitFrame(NativeAvKit.Send(NativeAvKit.Class("AVPlayerView"), "alloc"));
                var text = NativeAvKit.String(request.Source.AbsoluteUri);
                var url = NativeAvKit.Send(NativeAvKit.Class("NSURL"), "URLWithString:", text);
                var player = NativeAvKit.Send(NativeAvKit.Class("AVPlayer"), "playerWithURL:", url);
                if (_view == 0 || player == 0) throw new InvalidOperationException(AppText.Get("ui.media.macos.create.failed"));
                _player = NativeAvKit.Send(player, "retain");
                NativeAvKit.Set(_view, "setPlayer:", _player);
                NativeAvKit.SetInteger(_view, "setControlsStyle:", 1); // AVPlayerViewControlsStyleInline.
                NativeAvKit.SetBooleanIfSupported(_view, "setShowsFullScreenToggleButton:", true);
                NativeAvKit.SetBooleanIfSupported(_view, "setShowsSharingServiceButton:", false);
                if (request.ResumePosition > TimeSpan.Zero) NativeAvKit.Seek(_player, request.ResumePosition);
                if (_playRequested) NativeAvKit.Command(_player, "play");
                return new PlatformHandle(_view, "NSView");
            }
            catch
            {
                ReleasePlayer();
                if (_view != 0) { NativeAvKit.Command(_view, "release"); _view = 0; }
                throw;
            }
            finally { NativeAvKit.Command(pool, "drain"); }
        }
        protected override void DestroyNativeControlCore(IPlatformHandle control)
        {
            ReleasePlayer();
            if (_view != 0) { NativeAvKit.Command(_view, "release"); _view = 0; }
        }
        public void Play() { _playRequested = true; if (_player != 0) NativeAvKit.Command(_player, "play"); }
        public void Pause() { _playRequested = false; if (_player != 0) NativeAvKit.Command(_player, "pause"); }
        public void ReleasePlayer()
        {
            Pause();
            if (_view != 0) NativeAvKit.Set(_view, "setPlayer:", 0);
            if (_player != 0) { NativeAvKit.Command(_player, "release"); _player = 0; }
        }
    }

    private static class NativeAvKit
    {
        private const string ObjectiveC = "/usr/lib/libobjc.A.dylib";
        private static bool _loaded;
        public static void EnsureLoaded()
        {
            if (_loaded) return;
            // Framework handles remain loaded for the lifetime of Objective-C classes.
            NativeLibrary.Load("/System/Library/Frameworks/AVFoundation.framework/AVFoundation");
            NativeLibrary.Load("/System/Library/Frameworks/AVKit.framework/AVKit");
            if (Class("AVPlayerView") == 0) throw new PlatformNotSupportedException(AppText.Get("ui.media.macos.unavailable"));
            _loaded = true;
        }
        [DllImport(ObjectiveC, EntryPoint = "objc_getClass")] private static extern nint GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjectiveC, EntryPoint = "sel_registerName")] private static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")] private static extern nint Message(nint receiver, nint selector);
        [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")] private static extern nint MessageArgument(nint receiver, nint selector, nint argument);
        [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")] private static extern nint MessageString(nint receiver, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string argument);
        [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")] private static extern void MessageVoid(nint receiver, nint selector);
        [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")] private static extern void MessageSet(nint receiver, nint selector, nint argument);
        [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")] private static extern void MessageBoolean(nint receiver, nint selector, byte argument);
        [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")] private static extern byte MessageResponds(nint receiver, nint selector, nint argument);
        [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")] private static extern nint MessageFrame(nint receiver, nint selector, NativeRect frame);
        [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")] private static extern void MessageTime(nint receiver, nint selector, NativeTime time);
        [StructLayout(LayoutKind.Sequential)] private readonly struct NativeRect(double x, double y, double width, double height)
        { public readonly double X = x, Y = y, Width = width, Height = height; }
        [StructLayout(LayoutKind.Sequential)] private readonly struct NativeTime(long value)
        { public readonly long Value = value; public readonly int Timescale = 1000; public readonly uint Flags = 1; public readonly long Epoch = 0; }
        public static nint Class(string name) => GetClass(name);
        public static nint Send(nint receiver, string selector) => Message(receiver, Selector(selector));
        public static nint Send(nint receiver, string selector, nint argument) => MessageArgument(receiver, Selector(selector), argument);
        public static nint String(string value) => MessageString(Class("NSString"), Selector("stringWithUTF8String:"), value);
        public static nint InitFrame(nint receiver) => MessageFrame(receiver, Selector("initWithFrame:"), new(0, 0, 960, 540));
        public static void Set(nint receiver, string selector, nint argument) => MessageSet(receiver, Selector(selector), argument);
        public static void SetInteger(nint receiver, string selector, nint argument) => Set(receiver, selector, argument);
        public static void SetBooleanIfSupported(nint receiver, string selector, bool value)
        {
            var method = Selector(selector);
            if (MessageResponds(receiver, Selector("respondsToSelector:"), method) != 0) MessageBoolean(receiver, method, value ? (byte)1 : (byte)0);
        }
        public static void Command(nint receiver, string selector) { if (receiver != 0) MessageVoid(receiver, Selector(selector)); }
        public static void Seek(nint player, TimeSpan position) => MessageTime(player, Selector("seekToTime:"), new((long)position.TotalMilliseconds));
    }
}
