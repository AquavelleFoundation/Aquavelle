// SPDX-License-Identifier: MPL-2.0
#if WINDOWS
using System.Globalization;
using System.Net;
using System.Runtime.ExceptionServices;
using Aquavelle.Application.Services;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Avalonia.Presentation;
using Avalonia.Threading;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Forms = System.Windows.Forms;

namespace Aquavelle.Platform.Desktop.Media;

/// <summary>A dedicated restricted MP4 player; no general-purpose web browsing or injected credentials.</summary>
internal sealed class WindowsMediaPlayback(Func<Window?> owner, LocalStorageIdentity storage) : IMediaPlayback
{
    private readonly OperationAdmission _opens = new(16);
    private readonly SemaphoreSlim _replacement = new(1, 1);
    private readonly object _custodyGate = new();
    private readonly List<BindingHold> _heldBindings = [];
    private Player? _current;
    private Player? _retiring;
    private volatile bool _disposed;
    private volatile bool _bindingFailed;
    private Task? _disposeTask, _disposeWorker;
    private readonly bool _runtimeAvailable = ProbeRuntimeAvailability();
    public MediaPlaybackAvailability Availability => _runtimeAvailable
        ? new(true, AppText.Get("ui.media.windows.rendition.notice")) { SupportsHls = false, SupportsSidecarCaptions = true }
        : new(false, AppText.Get("ui.media.windows.runtime.required")) { SupportsHls = false };

    private static bool ProbeRuntimeAvailability()
    {
        try
        {
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
            return true;
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or DllNotFoundException or BadImageFormatException)
        { return false; }
    }

    public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfBindingFailed();
        if (!_opens.TryReserve(out var open)) throw new InvalidOperationException(AppText.Get("retry"));
        Player player;
        OperationAdmission.Reservation startup;
        Task actual;
        try
        {
            player = new Player();
            if (!player.Startup.TryReserve(out var slot)) throw new InvalidOperationException(AppText.Get("retry"));
            startup = slot;
            try { actual = PlayerDispatcher.RunAsync(() => OpenCoreAsync(player, request, cancellationToken), cancellationToken); }
            catch { startup.AbandonBeforeTask(); throw; }
        }
        catch { open.AbandonBeforeTask(); throw; }
        player.StartupTask = actual;
        BindRetained(startup, actual);
        BindRetained(open, actual);
        return actual;
    }

    private async Task OpenCoreAsync(Player player, MediaPlaybackRequest request, CancellationToken cancellationToken)
    {
        var entered = false;
        try
        {
            await _replacement.WaitAsync(cancellationToken);
            entered = true;
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfBindingFailed();
            if (!request.ContentType.Equals("video/mp4", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException(AppText.Get("ui.media.windows.rendition.required"));
            if (!Availability.Available) throw new PlatformNotSupportedException(Availability.Reason);
            if ((_current ?? _retiring) is { } previous) await EnsureClose(previous);
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfBindingFailed();
            _current = player;
            var allowed = new HashSet<string>(StringComparer.Ordinal) { request.Source.AbsoluteUri };
            foreach (var caption in request.Captions) allowed.Add(new Uri(caption.Url).AbsoluteUri);
            var previousContext = SynchronizationContext.Current;
            var autoInstall = Forms.WindowsFormsSynchronizationContext.AutoInstall;
            Forms.WindowsFormsSynchronizationContext.AutoInstall = false;
            Forms.Form form;
            WebView2 view;
            try
            {
                form = new Forms.Form { Text = AppText.Get("ui.media.desktop.window.title"), Width = 960, Height = 600,
                    MinimumSize = new System.Drawing.Size(360, 240), StartPosition = Forms.FormStartPosition.CenterParent };
                player.Window = form;
                view = new WebView2 { Dock = Forms.DockStyle.Fill, AllowExternalDrop = false,
                    CreationProperties = new CoreWebView2CreationProperties { IsInPrivateModeEnabled = true, ProfileName = "AquavelleMedia" } };
                player.View = view;
                form.Controls.Add(view);
            }
            finally
            {
                Forms.WindowsFormsSynchronizationContext.AutoInstall = autoInstall;
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
            form.Deactivate += (_, _) =>
            {
                if (!IsCurrent(player)) return;
                try { _ = RequestPause(player); }
                catch (Exception error) { player.PauseFailure ??= error; }
            };
            form.FormClosing += (_, args) =>
            {
                if (player.RetiringResources) return;
                args.Cancel = true;
                _ = EnsureClose(player);
            };
            form.FormClosed += (_, _) =>
            {
                if (!player.RetiringResources) _ = EnsureClose(player);
            };
            var handle = owner()?.TryGetPlatformHandle();
            RequireCurrent(player, cancellationToken);
            if (handle is not null && handle.Handle != IntPtr.Zero) form.Show(new WindowOwner(handle.Handle)); else form.Show();
            RequireCurrent(player, cancellationToken);
            // No public profile/cache data is placed in the WebView data directory.
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: storage.MediaPlayerDirectory);
            RequireCurrent(player, cancellationToken);
            await view.EnsureCoreWebView2Async(environment);
            RequireCurrent(player, cancellationToken);
                var core = view.CoreWebView2;
                core.CookieManager.DeleteAllCookies();
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsWebMessageEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsBuiltInErrorPageEnabled = false;
                core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
                core.NewWindowRequested += (_, args) => args.Handled = true;
                core.DownloadStarting += (_, args) => args.Cancel = true;
                core.NavigationStarting += (_, args) => args.Cancel = args.Uri != "about:blank";
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, args) =>
                {
                    if (args.Request.Uri == "about:blank" || allowed.Contains(args.Request.Uri)) return;
                    args.Response = environment.CreateWebResourceResponse(Stream.Null, 403, "Blocked", "Content-Type: text/plain\r\nCache-Control: no-store");
                };
                var sources = WebUtility.HtmlEncode(request.Source.AbsoluteUri);
                var tracks = string.Join("", request.Captions.Select(caption =>
                    "<track kind=\"subtitles\" src=\"" + WebUtility.HtmlEncode(caption.Url) + "\" srclang=\"" +
                    WebUtility.HtmlEncode(caption.Language) + "\" label=\"" + WebUtility.HtmlEncode(caption.Language + " · " + caption.Quality) + "\">"));
                var start = Math.Max(0, request.ResumePosition.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                // HTML is authored here. Resource filtering permits exact supplied media/caption URLs only.
                RequireCurrent(player, cancellationToken);
                core.NavigateToString("<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"referrer\" content=\"no-referrer\">" +
                    "<style>html,body{margin:0;width:100%;height:100%;background:#071e23;color:white}video{width:100%;height:100%;object-fit:contain}</style>" +
                    "</head><body><video id=\"player\" controls playsinline preload=\"metadata\" crossorigin=\"anonymous\" aria-label=\"" +
                    WebUtility.HtmlEncode(AppText.Get("ui.media.video.playback")) + "\">" +
                    "<source src=\"" + sources + "\" type=\"video/mp4\">" + tracks + "</video>" +
                    "<script>const p=document.getElementById('player');p.addEventListener('loadedmetadata',()=>{p.currentTime=" + start + ";},{once:true});</script></body></html>");
                // Native controls require a second explicit Play click; no autoplay/browser policy bypass.
        }
        catch (Exception error)
        {
            player.StartupFailure = error;
            player.Closing = true;
            var cleanup = new PresentationCleanup(error);
            if (_bindingFailed)
            {
                // Keep native dependencies when a started task has held accounting custody.
                cleanup.Attempt(ThrowIfBindingFailed);
                cleanup.ThrowIfFailed();
            }
            var retirement = new PresentationCleanup();
            try { await JoinPauseAsync(player); }
            catch (Exception failure) { retirement.Attempt(() => ExceptionDispatchInfo.Capture(failure).Throw()); }
            try { await NextUiTurn(); RetireNative(player); }
            catch (Exception failure) { retirement.Attempt(() => ExceptionDispatchInfo.Capture(failure).Throw()); }
            try { retirement.ThrowIfFailed(); }
            catch (Exception failure) { player.RetirementFailure = failure; cleanup.Attempt(() => ExceptionDispatchInfo.Capture(failure).Throw()); }
            ClearRetiredIdentity(player);
            cleanup.ThrowIfFailed();
            throw;
        }
        finally { if (entered) _replacement.Release(); }
    }

    public Task PauseAsync(CancellationToken cancellationToken = default) => PlayerDispatcher.RunAsync(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfBindingFailed();
        return _current is { } player && IsCurrent(player) ? RequestPause(player) : Task.CompletedTask;
    }, cancellationToken);

    private Task RequestPause(Player player)
    {
        if (!IsCurrent(player)) return Task.CompletedTask;
        player.PausePending = true;
        if (player.PauseTask is { IsCompleted: false } running) return running;
        if (!player.Pauses.TryReserve(out var reservation)) throw new InvalidOperationException(AppText.Get("retry"));
        Task actual;
        try { actual = PausePumpAsync(player); }
        catch { reservation.AbandonBeforeTask(); throw; }
        player.PauseTask = actual;
        BindRetained(reservation, actual);
        player.PauseObservation = ObservePauseAsync(player, actual);
        return actual;
    }

    private async Task PausePumpAsync(Player player)
    {
        // Publish the actual pump task before any script/native callback can reenter.
        await NextUiTurn();
        while (player.PausePending && IsCurrent(player))
        {
            player.PausePending = false;
            if (player.View?.CoreWebView2 is { } core)
                await core.ExecuteScriptAsync("document.getElementById('player')?.pause();");
        }
    }

    private static async Task ObservePauseAsync(Player player, Task actual)
    {
        try { await actual; }
        catch (Exception error) { player.PauseFailure ??= error; }
    }

    public Task CloseAsync(CancellationToken cancellationToken = default) => PlayerDispatcher.RunAsync(() =>
    {
        ThrowIfBindingFailed();
        return (_current ?? _retiring) is { } player ? EnsureClose(player) : Task.CompletedTask;
    }, cancellationToken);

    private Task EnsureClose(Player player)
    {
        if (player.CloseTask is { } existing) return existing;
        var outcome = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.CloseTask = outcome.Task; // Reserve before FormClosing or dispatcher reentry.
        player.Closing = true;
        player.PausePending = false;
        _retiring = player;
        _ = player.Startup.CloseAdmission();
        _ = player.Pauses.CloseAdmission();
        try
        {
            Dispatcher.UIThread.Post(() => player.CloseWorker = CompleteCloseAsync(player, outcome), DispatcherPriority.Normal);
        }
        catch (Exception error)
        {
            player.RetirementFailure ??= error;
            outcome.TrySetException(error);
        }
        return outcome.Task;
    }

    private async Task CompleteCloseAsync(Player player, TaskCompletionSource<bool> outcome)
    {
        try
        {
            ThrowIfBindingFailed();
            await player.Startup.CloseAdmission();
            ThrowIfBindingFailed();
            if (player.RetirementFailure is { } previous)
                ExceptionDispatchInfo.Capture(previous).Throw();
            var cleanup = new PresentationCleanup();
            try { await JoinPauseAsync(player); }
            catch (Exception error) { cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(() => RetireNative(player));
            cleanup.ThrowIfFailed();
            ClearRetiredIdentity(player);
            outcome.TrySetResult(true);
        }
        catch (Exception error)
        {
            player.RetirementFailure ??= error;
            outcome.TrySetException(error);
        }
    }

    private static async Task JoinPauseAsync(Player player)
    {
        player.PausePending = false;
        await player.Pauses.CloseAdmission();
        if (player.PauseTask is { } actual) await actual;
        if (player.PauseFailure is { } failure) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RetireNative(Player player)
    {
        if (player.RetirementAttempted)
        {
            if (player.NativeFailure is { } previous) ExceptionDispatchInfo.Capture(previous).Throw();
            return;
        }
        player.RetirementAttempted = true;
        player.RetiringResources = true;
        var cleanup = new PresentationCleanup();
        if (player.Window is { } window)
        {
            cleanup.Attempt(window.Close);
            cleanup.Attempt(window.Dispose);
        }
        if (player.View is { } view) cleanup.Attempt(view.Dispose);
        try { cleanup.ThrowIfFailed(); }
        catch (Exception error) { player.NativeFailure = error; throw; }
        player.Window = null;
        player.View = null;
    }

    private void ClearRetiredIdentity(Player player)
    {
        if (!player.RetirementAttempted || player.RetirementFailure is not null) return;
        if (ReferenceEquals(_current, player)) _current = null;
        if (ReferenceEquals(_retiring, player)) _retiring = null;
    }

    private bool IsCurrent(Player player) => ReferenceEquals(_current, player) && !player.Closing && !_disposed && !_bindingFailed;
    private void RequireCurrent(Player player, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent(player)) throw new OperationCanceledException(AppText.Get("ui.media.player.context.changed"));
    }

    private void BindRetained(OperationAdmission.Reservation reservation, Task actual)
    {
        try { reservation.Bind(actual); }
        catch (Exception error)
        {
            var held = new BindingHold(reservation, actual, error);
            lock (_custodyGate) { _heldBindings.Add(held); _bindingFailed = true; }
            _ = _opens.CloseAdmission();
            held.Observation = ObserveHeldAsync(held);
        }
    }

    private static async Task ObserveHeldAsync(BindingHold held)
    {
        try { await held.Actual; }
        catch (Exception error) { held.OutcomeFailure = error; }
    }

    private void ThrowIfBindingFailed()
    {
        if (!_bindingFailed) return;
        BindingHold[] held;
        lock (_custodyGate) held = _heldBindings.ToArray();
        var cleanup = new PresentationCleanup();
        foreach (var failure in held)
        {
            cleanup.Attempt(() => ExceptionDispatchInfo.Capture(failure.SetupFailure).Throw());
            if (Volatile.Read(ref failure.OutcomeFailure) is { } original) cleanup.Attempt(() => ExceptionDispatchInfo.Capture(original).Throw());
        }
        cleanup.ThrowIfFailed(); // Do not retry a held reservation or claim drainage.
    }

    public ValueTask DisposeAsync()
    {
        TaskCompletionSource<bool> outcome;
        lock (_custodyGate)
        {
            if (_disposeTask is { } existing) return new ValueTask(existing);
            outcome = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = outcome.Task;
            _disposed = true;
        }
        var drained = _opens.CloseAdmission();
        try { Dispatcher.UIThread.Post(() => _disposeWorker = CompleteDisposeAsync(drained, outcome), DispatcherPriority.Normal); }
        catch (Exception error) { outcome.TrySetException(error); }
        return new ValueTask(outcome.Task);
    }

    private async Task CompleteDisposeAsync(Task drained, TaskCompletionSource<bool> outcome)
    {
        try
        {
            ThrowIfBindingFailed();
            await drained;
            ThrowIfBindingFailed();
            if ((_current ?? _retiring) is { } player) await EnsureClose(player);
            _replacement.Dispose();
            outcome.TrySetResult(true);
        }
        catch (Exception error) { outcome.TrySetException(error); }
    }

    private static Task NextUiTurn()
    {
        var next = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() => next.TrySetResult(true), DispatcherPriority.Normal);
        return next.Task;
    }

    private sealed class Player
    {
        public readonly OperationAdmission Startup = new(1);
        public readonly OperationAdmission Pauses = new(1);
        public Forms.Form? Window;
        public WebView2? View;
        public Task? StartupTask, PauseTask, PauseObservation, CloseTask, CloseWorker;
        public Exception? StartupFailure, PauseFailure, RetirementFailure, NativeFailure;
        public bool PausePending, Closing, RetirementAttempted, RetiringResources;
    }
    private sealed class BindingHold(OperationAdmission.Reservation reservation, Task actual, Exception setupFailure)
    {
        public readonly OperationAdmission.Reservation Reservation = reservation;
        public readonly Task Actual = actual;
        public readonly Exception SetupFailure = setupFailure;
        public Task? Observation;
        public Exception? OutcomeFailure;
    }
    private sealed class WindowOwner(nint handle) : Forms.IWin32Window { public nint Handle => handle; }
}
#endif
