// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Shell;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Features.Onboarding;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Recovery;
using Aquavelle.Application.Services;
using Aquavelle.Assistant.Core;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Views;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Aquavelle.Presentation.Validation;
using Avalonia.Markup.Xaml;
using Innvt.Framework.AI.Abstractions;
using Innvt.Framework.AI.Ava;
using Innvt.Framework.Abstractions.Media;
using Innvt.Framework.Core.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Avalonia.Threading;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Layout;
using Innvt.Framework.Core.Lifecycle;
using Innvt.Framework.Core.Lifetime;

namespace Aquavelle.UI;

public partial class App : Avalonia.Application
{
    private ServiceProvider? _services;
    private MainViewModel? _main;
    private ILogger<App>? _logger;
    private Task _startup = Task.CompletedTask;
    private Task _startupObservation = Task.CompletedTask;
    private Task? _shutdown;
    private Task? _shutdownWork;
    private Task<Exception?>? _shutdownPrefix;
    private Exception? _shutdownPrefixFailure;
    private bool _shutdownDispatchAttempted;
#pragma warning disable CS0414 // Retained original scheduling/entry/stage facts are inspected by the actual callback fixtures.
    private bool _shutdownDispatchReturned;
    private bool _shutdownCallbackEntered;
    private ShutdownPrefixStage _shutdownPrefixStage;
#pragma warning restore CS0414
    private enum ShutdownPrefixStage { NotEntered, Sealing, Posting, DisablingWindow, Returned }
    private Task? _preparation;
    private Task? _preparationObservation;
    private Task? _providerDisposal;
    private Exception? _shutdownFailure;
    private Exception? _departureFailure;
    private bool _compositionFailed;
    private bool _exitAllowed;
    private bool _desktopExited;
    private readonly TaskCompletionSource<Exception> _operationFailure = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static InnvtAppIdentity DefaultIdentity { get; } = new(
        brandId: "aquavelle",
        displayName: "Aquavelle",
        applicationId: "com.innvt.aquavelle",
        keychainService: LocalStorageIdentity.Default.CredentialService);

    public App()
    {
        InnvtApplicationConfigurator.Configure(this, DefaultIdentity);
    }

    // Opt-in original Desktop route only. The actual caller retains its common profile frame.
    public OriginalSynchronousLoopProducer? OriginalDesktopLoop { get; init; }
    public Action<App, OriginalSynchronousLoopProducer>? OriginalDesktopOuterProviderEligibility { get; init; }
    private bool _originalStartupReceived, _originalChildrenChecked, _originalProviderDisposalAttempted;
    private Task? _originalDesktopChildren;
    private Task[]? _originalDesktopChildSources;
    private ValueTask _originalProviderDisposalValue;
    private Exception? _originalProviderDisposalFailure;
    public static Action<IServiceCollection>? PlatformServiceRegistration { get; set; }
    public LocalStorageIdentity StorageIdentity { get; set; } = LocalStorageIdentity.Default;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (_services is not null)
            throw new InvalidOperationException("The application has already been initialized.");

        ValidationSetup.UseCommandValidation();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddDebug());
        services.AddSingleton(StorageIdentity);
        services.AddSingleton(_ => new AppLocaleService(StorageIdentity.LanguagePreferencesPath));
        services.AddSingleton(_ => new WorkspaceArchiveFiles { GetTopLevel = () => NativeHost.TopLevel });
        services.AddSingleton<IWorkspaceArchiveFiles>(provider => provider.GetRequiredService<WorkspaceArchiveFiles>());
        services.AddSingleton<ILocalAttachmentFiles>(provider => provider.GetRequiredService<WorkspaceArchiveFiles>());
        services.AddSingleton<IAuthorizationBrowser>(_ => new ExternalAuthorizationBrowser { GetTopLevel = () => NativeHost.TopLevel });
        services.AddSingleton(provider => new CloudSessionViewModel(provider.GetRequiredService<ICloudAuthorizationService>(), StorageIdentity.CloudConfigurationPath));
        services.AddSingleton(provider => new ConnectedDraftStore(provider.GetRequiredService<ISecureStorageService>(), StorageIdentity.ConnectedDraftsDirectory));
        services.AddSingleton<PlatformWorkspace>();
        services.AddSingleton(_ => new UnifiedAiServiceOptions
        {
            AllowCloudEgress = false,
            AllowStagedNativeRuntimeOpen = false,
            PreferNativeSystem1Guard = true,
            ReportedHardwareTier = AiHardwareTier.DesktopUnifiedMemory,
        });
        services.AddSingleton<IAiSystem1SafetyGuard>(_ => AvaSystem1BaselineSafetyGuard.Instance);
        services.AddSingleton<IAiCloudCredentialProvider>(provider => provider.GetRequiredService<PlatformWorkspace>().LocalSessionConsent.CloudCredentialProvider);
        services.AddSingleton<IAiLocalModelCachePathResolver>(provider => provider.GetRequiredService<PlatformWorkspace>().LocalSessionConsent.LocalModelCachePathResolver);
        services.AddSingleton<AiLocalModelCacheLocation>(provider =>
            provider.GetRequiredService<PlatformWorkspace>().LocalSessionConsent.LocalModelCacheLocation
            ?? AvaLocalModelCachePathResolver.Instance.Resolve(new Innvt.Framework.Abstractions.Lifecycle.CanonicalLocalInstanceRoleBinding(
                string.Equals(StorageIdentity.Channel, "development", StringComparison.Ordinal)
                    ? Innvt.Framework.Abstractions.Lifecycle.LocalInstanceRole.Development
                    : Innvt.Framework.Abstractions.Lifecycle.LocalInstanceRole.Installed,
                OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()
                    ? Innvt.Framework.Abstractions.Lifecycle.LocalInstanceHostKind.Mobile
                    : Innvt.Framework.Abstractions.Lifecycle.LocalInstanceHostKind.Desktop,
                "aquavelle-app",
                StorageIdentity.DataDirectory,
                ".instance.lock")));
        services.AddSingleton<ConsentedUnifiedAiClient>(provider => provider.GetRequiredService<PlatformWorkspace>().LocalSessionConsent.ConsentedAiClient);
        services.AddSingleton<IUnifiedAiClient>(provider => provider.GetRequiredService<PlatformWorkspace>().LocalSessionConsent.UnifiedAiClient);
        services.AddSingleton<IUnifiedAiChatClient>(provider => provider.GetRequiredService<IUnifiedAiClient>());
        services.AddSingleton<IUnifiedAiEmbeddingClient>(provider => provider.GetRequiredService<IUnifiedAiClient>());
        services.AddSingleton<IAiRuntimeAvailabilitySource>(provider => provider.GetRequiredService<IUnifiedAiClient>());
        services.AddSingleton<AquavelleWorkspaceIntelligenceService>(provider => provider.GetRequiredService<PlatformWorkspace>().LocalSessionConsent.Intelligence);
        services.AddSingleton<IMemKernelStore>(provider => provider.GetRequiredService<PlatformWorkspace>().LocalSessionConsent.MemKernelStore);
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<LocalProfileViewModel>();
        services.AddSingleton<AppearanceFormRecoveryStoreBridge>(_ => new(new JsonPresentationPreferenceStore(
            StorageIdentity.PresentationPreferencesPath)));
        services.AddSingleton<IPresentationPreferenceStore>(provider => provider.GetRequiredService<AppearanceFormRecoveryStoreBridge>());
        services.AddSingleton(provider =>
        {
            var bridge = provider.GetRequiredService<AppearanceFormRecoveryStoreBridge>();
            var appearance = new AppearanceViewModel(bridge, provider.GetRequiredService<IVisualEnvironment>());
            bridge.Attach(appearance); // Original live participant exists before Main starts initialization.
            return appearance;
        });
        services.AddSingleton<IBoundedRasterHeaderInspector, SupportedRasterHeaderAdmission>();
        services.AddSingleton<IAdaptivePostureNavigationPlanner, AdaptivePostureNavigationPlanner>();
        services.AddSingleton<ICrossDeviceContinuityHandoffCoordinator>(_ => new CrossDeviceContinuityHandoffCoordinator());
        services.AddSingleton<ContinuityTransportRoutingCoordinator>();
        services.AddSingleton<AquavelleContinuityAdapter>();
        var register = PlatformServiceRegistration
            ?? throw new InvalidOperationException("The platform must register local application services.");
        register(services);
        services.AddSingleton(provider => new AquavelleOnboardingCoordinator(
            provider.GetRequiredService<LocalStorageIdentity>(),
            provider.GetService<IPqcWorkspaceArchiveService>(),
            ct => provider.GetRequiredService<WorkspaceArchiveFiles>().PickBackupFolderAsync(ct),
            snapshotVault: provider.GetService<IBackupSnapshotVaultService>()));
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _services = provider;
        var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        if (desktop is not null)
            AttachDesktopShutdownHandlers(desktop);
        var frameworkCompletionStarted = false;
        try
        {
            _logger = provider.GetRequiredService<ILogger<App>>();
            var mainVm = provider.GetRequiredService<MainViewModel>();
            _main = mainVm;
            mainVm.AttachWindowRegionSource(provider.GetService<IWindowRegionSnapshotSource>());
            if (desktop is not null)
                mainVm.AttachQuitHandler(() => RequestShutdown(desktop));
            mainVm.SetOperationDiagnostic(ReportOperationFailure);
            if (ApplicationLifetime is IActivityApplicationLifetime activityLifetime)
                activityLifetime.MainViewFactory = () => new MainView(mainVm);
            else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
                singleView.MainView = new MainView(mainVm);
            else if (desktop is not null)
            {
                var window = new MainWindow(mainVm);
                AttachMainWindowClosingHandler(window, desktop);
                desktop.MainWindow = window;
            }
            frameworkCompletionStarted = true;
            base.OnFrameworkInitializationCompleted();
            // Show the shell immediately. Retain the actual full startup envelope, including child startup.
            _startup = mainVm.InitializeAsync();
            _originalStartupReceived = true;
            _startupObservation = ObserveAsync(_startup);
        }
        catch (Exception error) when (desktop is not null)
        {
            // Even partial resolution may have created factory-owned asynchronous media services.
            _compositionFailed = true;
            LogFailure(error);
            if (!frameworkCompletionStarted) base.OnFrameworkInitializationCompleted();
            RequestShutdown(desktop);
        }
    }

    private void ReportOperationFailure(Exception error)
    {
        // The first fatal accounting error is visible even if a held reservation cannot settle.
        _operationFailure.TrySetResult(error);
        LogFailure(error);
    }
    private void LogFailure(Exception error)
    {
        try
        {
            if (_logger is { } logger) logger.LogError(error, "Application shutdown or admitted work could not complete.");
            else System.Diagnostics.Debug.WriteLine(error); // Conditional Debug fallback before logger resolution.
        }
        catch (Exception loggingError)
        {
            var diagnosed = new AggregateException(error, loggingError);
            Interlocked.CompareExchange(ref _shutdownFailure, diagnosed, null);
            _operationFailure.TrySetResult(diagnosed);
        }
    }
    private async Task ObserveAsync(Task actual)
    {
        try { await actual; }
        catch (Exception error) { ReportOperationFailure(error); }
    }

    internal void AttachDesktopShutdownHandlers(IClassicDesktopStyleApplicationLifetime desktop)
    {
        desktop.ShutdownRequested += (_, args) =>
        {
            if (_exitAllowed) return;
            if (TryBeginTerminalFailureExit(desktop, closingWindow: null)) return;
            args.Cancel = true;
            RequestShutdown(desktop);
        };
        desktop.Exit += (_, _) => _desktopExited = true;
    }

    internal void AttachMainWindowClosingHandler(Window window, IClassicDesktopStyleApplicationLifetime desktop)
    {
        window.Closing += (_, args) =>
        {
            if (_exitAllowed) return;
            if (TryBeginTerminalFailureExit(desktop, closingWindow: window)) return;
            args.Cancel = true;
            RequestShutdown(desktop);
        };
    }

    private bool CanExitAfterTerminalFailure() =>
        Volatile.Read(ref _shutdownFailure) is not null
        && ((_shutdown is { IsCompleted: true } && (_shutdownWork is null || _shutdownWork.IsCompleted))
            || (_shutdownDispatchAttempted && !_shutdownDispatchReturned && !_shutdownCallbackEntered));

    private bool TryBeginTerminalFailureExit(IClassicDesktopStyleApplicationLifetime desktop, Window? closingWindow)
    {
        if (!CanExitAfterTerminalFailure()) return false;
        _exitAllowed = true;
        if (closingWindow is null) return true;
        void OnTerminalExitClosed(object? _, EventArgs __)
        {
            closingWindow.Closed -= OnTerminalExitClosed;
            if (!_desktopExited) desktop.Shutdown();
        }
        closingWindow.Closed += OnTerminalExitClosed;
        return true;
    }

    private void RequestShutdown(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_shutdown is not null) return;
        try
        {
            // Review managed unfinished input while its original editor/command owners remain open.
            if (!_compositionFailed && _main is { } main && !main.TryResolveDeparture()) return;
        }
        catch (Exception error)
        {
            // A borrowed navigation/property listener cannot escape the native close callback.
            // No shutdown reservation, cancellation or disposal was started by this failed review.
            Interlocked.CompareExchange(ref _departureFailure, error, null);
            LogFailure(error);
            return;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _shutdown = completion.Task; // Reserve one outcome before any callback/property publication.
        var prefix = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _shutdownPrefix = prefix.Task;
        try
        {
            _shutdownPrefixStage = ShutdownPrefixStage.Sealing;
            // Appearance's original capture/seal listeners can fail after only some owners close.
            _main?.SealInteractiveAdmission();
            _shutdownPrefixStage = ShutdownPrefixStage.Posting;
            _shutdownDispatchAttempted = true;
            // An entered callback waits for this same prefix, even if a borrowed listener pumps jobs.
            Dispatcher.UIThread.Post(() =>
            {
                _shutdownCallbackEntered = true;
                _shutdownWork = ShutdownAsync(desktop, completion, prefix.Task);
            });
            _shutdownDispatchReturned = true;
            _shutdownPrefixStage = ShutdownPrefixStage.DisablingWindow;
            if (desktop.MainWindow is { } window) window.IsEnabled = false;
            _shutdownPrefixStage = ShutdownPrefixStage.Returned;
            prefix.TrySetResult(null);
        }
        catch (Exception error)
        {
            Interlocked.CompareExchange(ref _shutdownPrefixFailure, error, null);
            LogFailure(error);
            Interlocked.CompareExchange(ref _shutdownFailure, error, null);
            // This is a prefix outcome, not evidence that a queued callback has retired.
            prefix.TrySetResult(Volatile.Read(ref _shutdownPrefixFailure));
            if (!_shutdownDispatchAttempted)
            {
                // No callback was attempted: retain the partial seal and refuse cleanup, without retry.
                completion.TrySetException(Volatile.Read(ref _shutdownFailure) ?? error);
                _ = completion.Task.Exception;
            }
            // A throwing Post may already have queued work. Its reservation stays held until an
            // actual callback enters; neither a scheduler throw nor a faulted proxy proves retirement.
        }
    }
    private async Task ShutdownAsync(IClassicDesktopStyleApplicationLifetime desktop, TaskCompletionSource completion,
        Task<Exception?> prefix)
    {
        try
        {
            var prefixFailure = await prefix;
            if (prefixFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(prefixFailure).Throw();
            _services?.GetService<Innvt.Framework.Abstractions.Security.IInnvtSecureStorageController>()?.NotifyShuttingDown();
            if (OriginalDesktopLoop is not null && (!_originalStartupReceived || _main is null))
                throw new InvalidOperationException("Original Desktop startup/partial service children are not a received closed graph.");
            if (_main is { } main)
            {
                _preparation = main.PrepareShutdownAsync();
                _preparationObservation = ObserveAsync(_preparation);
                Task? originalChildren = null;
                if (OriginalDesktopLoop is { } loop)
                {
                    // Real closed startup/preparation producers, not an empty fallback or this loop's promise.
                    // PrepareShutdownAsync retains/joins its actual late selected-input and feature children.
                    _originalDesktopChildSources = [_startup, _startupObservation, _preparation, _preparationObservation];
                    var children = Task.WhenAll(_originalDesktopChildSources);
                    _originalDesktopChildren = originalChildren = children; // Retain SAME field/local before receive/inspect/await.
                    loop.ReceiveOriginalChildrenDrain(this, children);
                }
                var settled = Task.WhenAll(_startupObservation, _preparationObservation);
                await Task.WhenAny(settled, _operationFailure.Task);
                if (_operationFailure.Task.IsCompleted)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(await _operationFailure.Task).Throw();
                await settled;
                // Observation does not turn a fault into successful preparation.
                await _startup; await _preparation;
                // Join the SAME received aggregate while the original dispatcher is still alive.
                if (originalChildren is { } receivedChildren) await receivedChildren;
            }
            if (_operationFailure.Task.IsCompleted)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(await _operationFailure.Task).Throw();
            // No manual disposal of DI-owned VMs/media. Retain and await the provider's first actual task.
            if (OriginalDesktopLoop is null && _services is { } provider)
            {
                _providerDisposal = provider.DisposeAsync().AsTask();
                await _providerDisposal;
            }
            _exitAllowed = true;
            desktop.Shutdown();
            completion.TrySetResult();
        }
        catch (Exception error)
        {
            // A prefix failure was already diagnosed by its original caller. The actual callback
            // now records its refusal; it never retries a partial seal or begins dependency cleanup.
            if (!ReferenceEquals(error, Volatile.Read(ref _shutdownPrefixFailure))) LogFailure(error);
            Interlocked.CompareExchange(ref _shutdownFailure, error, null);
            // A failed drain/preservation keeps dependencies. Failed provider disposal is never retried.
            completion.TrySetException(Volatile.Read(ref _shutdownFailure) ?? error);
            _ = completion.Task.Exception; // Retained fault is explicitly observed, never an async-void exit.
        }

    }

    /// <summary>Original Desktop caller's post-loop closed-child check; no common final or native authority.</summary>
    public void CheckOriginalDesktopChildrenReturned(OriginalSynchronousLoopProducer sameProducer,
        object actualChildrenReceiver, Task exactChildrenFullTask)
    {
        if (!ReferenceEquals(sameProducer, OriginalDesktopLoop) || !ReferenceEquals(actualChildrenReceiver, this)
            || !ReferenceEquals(exactChildrenFullTask, _originalDesktopChildren) || _originalDesktopChildSources is not { } sources
            || !_originalStartupReceived || _main is null || _preparation is null || _preparationObservation is null
            || sources.Length != 4 || !ReferenceEquals(sources[0], _startup) || !ReferenceEquals(sources[1], _startupObservation)
            || !ReferenceEquals(sources[2], _preparation) || !ReferenceEquals(sources[3], _preparationObservation)
            || !exactChildrenFullTask.IsCompleted || sources.Any(task => !task.IsCompleted)
            || _shutdown is null || !_shutdown.IsCompleted || _shutdownWork is null || !_shutdownWork.IsCompleted
            || !_exitAllowed || _providerDisposal is not null)
            throw new InvalidOperationException("The actual original Desktop child/loop-control graph has not returned.");
        // Both actual native-close orchestration returns are separate from the ordinary child Task.
        _shutdown.GetAwaiter().GetResult(); _shutdownWork.GetAwaiter().GetResult();
        if (_shutdownFailure is { } failure) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        _originalChildrenChecked = true;
    }

    /// <summary>One outer DI disposal after the caller's actual common final and current native policy.</summary>
    /// <remarks>The original construction captures its mandatory outside-owner eligibility callback.
    /// UI-affine children have already returned while the dispatcher lived. A partial policy/Dispose/AsTask is not retried.</remarks>
    public Task DisposeOriginalDesktopProviderOnceAsync(OriginalSynchronousLoopProducer sameProducer)
    {
        if (!ReferenceEquals(sameProducer, OriginalDesktopLoop) || !_originalChildrenChecked)
            throw new InvalidOperationException("Original Desktop child return has not been checked.");
        if (_originalProviderDisposalAttempted)
        {
            if (_providerDisposal is { } actual) return actual;
            if (_originalProviderDisposalFailure is { } first) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
            throw new InvalidOperationException("The original provider disposal return was not received.");
        }
        var provider = _services ?? throw new InvalidOperationException("The original DI provider was not received.");
        var checkEligibility = OriginalDesktopOuterProviderEligibility
            ?? throw new InvalidOperationException("The original outside-provider eligibility owner was not received.");
        _originalProviderDisposalAttempted = true; // Reserve before borrowed eligibility or the real effect.
        try
        {
            checkEligibility(this, sameProducer); // Exact original Run/final/native owner, also on direct App entry.
            _originalProviderDisposalValue = provider.DisposeAsync();
            var actual = _originalProviderDisposalValue.AsTask(); _providerDisposal = actual;
            return actual;
        }
        catch (Exception error) { _originalProviderDisposalFailure = error; throw; }
    }

}
