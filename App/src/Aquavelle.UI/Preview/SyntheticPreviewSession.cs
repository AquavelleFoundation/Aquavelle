// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Welcome;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;
using Microsoft.Extensions.Logging.Abstractions;
using Avalonia.Threading;

namespace Aquavelle.UI.Preview;

/// <summary>Only the synthetic head supplies these explicit services. No production composition/fallback.</summary>
public sealed class SyntheticPreviewSession : IAsyncDisposable
{
    public LocalProfileViewModel Profile { get; }
    public AppearanceViewModel Appearance { get; }
    public WelcomeViewModel Welcome { get; }
    public LocalWorkspaceViewModel Local { get; }
    public Task OriginalStartupTask { get; private set; } = Task.CompletedTask;
    public Task? OriginalProfileStartupTask { get; private set; }
    public Task? OriginalLocalStartupTask { get; private set; }
    public Task? OriginalAppearanceStartupTask { get; private set; }
    public Task? OriginalStopTask { get; private set; }
    private bool _started, _stopping;

    public SyntheticPreviewSession(IAppInfoService info, IDatabaseInitializationService initialization,
        ILocalProfileService profile, IAccessibilityService accessibility, IPresentationPreferenceStore appearance,
        IVisualEnvironment environment, ILocalWorkspaceService local, ILocalAttachmentFiles unavailableFiles)
    {
        Dispatcher.UIThread.VerifyAccess();
        // Constructor reads only the packaged original catalogue. Do not initialize/save/import/remove it.
        // The invalid sentinel refuses accidental path operations rather than selecting a real default store.
        var locale = new AppLocaleService("\0synthetic-preview-no-preference-store");
        Profile = new(info, initialization, profile, accessibility, NullLogger<LocalProfileViewModel>.Instance);
        Appearance = new(appearance, environment);
        Local = new(local, unavailableFiles);
        Welcome = new(Profile, Appearance, locale);
    }
    public Task StartAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_started || _stopping) return OriginalStartupTask;
        _started = true;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actual = StartCoreAsync(entered.Task); OriginalStartupTask = actual;
        entered.SetResult(); return actual;
    }
    private async Task StartCoreAsync(Task entered)
    {
        await entered;
        if (_stopping) return;
        var appearance = Appearance.InitializeAsync(); OriginalAppearanceStartupTask = appearance; await appearance;
        if (_stopping) return;
        var profile = Profile.InitializeCommand.ExecuteAsync(null); OriginalProfileStartupTask = profile; await profile;
        if (_stopping || !Profile.IsReady) return;
        var local = Local.RefreshAsync(); OriginalLocalStartupTask = local; await local;
    }
    public Task BeginStop()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (OriginalStopTask is { } original) return original;
        _stopping = true;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actual = StopCoreAsync(entered.Task); OriginalStopTask = actual;
        entered.SetResult(); return actual;
    }
    private async Task StopCoreAsync(Task entered)
    {
        await entered;
        var cleanup = new PresentationCleanup(); Task? profile = null, local = null, appearance = null;
        // Every child is sealed/cancelled before any join; a failure cannot skip another owner.
        cleanup.Attempt(() => profile = Profile.BeginStop(cleanup));
        cleanup.Attempt(() => local = Local.BeginStop(cleanup));
        cleanup.Attempt(() => appearance = Appearance.BeginStop());
        foreach (var task in new[] { OriginalStartupTask, profile, local, appearance })
        {
            if (task is null) continue;
            try { await task; }
            catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        cleanup.Attempt(Welcome.Dispose); cleanup.Attempt(Profile.Dispose);
        cleanup.Attempt(Local.Dispose); cleanup.Attempt(Appearance.Dispose);
        cleanup.ThrowIfFailed();
    }
    public ValueTask DisposeAsync() => new(BeginStop());
}
