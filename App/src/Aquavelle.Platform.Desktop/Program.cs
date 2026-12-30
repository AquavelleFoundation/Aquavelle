// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Platform.Desktop.Services;
using Aquavelle.Platform.Desktop.Media;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Platform;
using Avalonia.Controls;
using Aquavelle.UI;
using Aquavelle.Presentation.Preferences;
using Avalonia;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Storage;
using Innvt.Framework.Avalonia.Desktop;
using Innvt.Framework.Core.Lifecycle;
using Innvt.Framework.Platform.Desktop.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Aquavelle.Platform.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Environment.ExitCode = RunDesktopMainEntry(args);
    }

    internal static int RunDesktopMainEntry(
        string[] args,
        TextWriter? errorWriter = null,
        Func<string[], int>? runner = null)
    {
        var stderr = errorWriter ?? Console.Error;
        try
        {
            return (runner ?? (a => RunDesktopMain(a)))(args);
        }
        catch (ArgumentException ex)
        {
            stderr.WriteLine($"Aquavelle startup refused (invalid arguments): {ex.Message}");
            return 2;
        }
        catch (ProcessProfileLeaseUnavailableException ex)
        {
            stderr.WriteLine($"Aquavelle startup refused (profile already in use: {ex.Reason}): {ex.Message}");
            return 3;
        }
        catch (LocalStorageException ex)
        {
            stderr.WriteLine($"Aquavelle startup refused (local storage check failed): {ex.Message}");
            return 4;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            stderr.WriteLine($"Aquavelle startup refused (storage admission unavailable): {ex.Message}");
            return 5;
        }
    }

    internal static int RunDesktopMain(
        string[] args,
        Action<LocalStorageIdentity, string[]>? startDesktopLifetime = null,
        Func<LocalStorageIdentity, LocalStorageIdentity>? identityScopeOverride = null,
        string? existingAncestorRootOverride = null,
        string? stagedOrArtifactsRoot = null)
    {
        var launch = ResolveDesktopLaunch(args, identityScopeOverride);
        var identity = launch.Identity;

        using var admission = DarwinProfileNativeAdmission.AcquireProtectedDesktopSession(
            identity,
            stagedOrArtifactsRoot,
            existingAncestorRootOverride);

        if (admission is not null)
            admission.TransitionToMutableLifecycleAsync(identity).GetAwaiter().GetResult();

        if (startDesktopLifetime is not null)
        {
            startDesktopLifetime(identity, launch.ForwardedArguments);
            return 0;
        }

        App.PlatformServiceRegistration = services =>
        {
            services.AddSingleton<IAccessibilityService, DesktopAccessibilityService>();
            var secureStorage = admission?.ProtectedProvider ?? new DesktopSecureStorageService(identity);
            services.AddSingleton<ISecureStorageService>(_ => secureStorage);
            if (secureStorage.SharedStorage is { } sharedSecureStorage)
                services.AddSingleton<Innvt.Framework.Abstractions.Security.IInnvtSecureStorageController>(sharedSecureStorage);
            if (admission is not null)
                services.AddSingleton<ProfileRecoveryMetadataFence>(_ => admission.RecoveryFence);
            services.AddSingleton<IVisualEnvironment, DesktopVisualEnvironment>();
            services.AddSingleton<IMediaPlayback>(_ => new DesktopMediaPlayback(new ExternalMediaPlayback(), () => NativeHost.TopLevel as Window, identity));
            services.AddSingleton<IAppUpdateManifestEvaluator, AppUpdateManifestEvaluator>();
            services.AddSingleton<IAppUninstallPlanner, AppUninstallPlanner>();
            services.AddSingleton<IExistingPrivateDiagnosticRootFactory, ExistingOnlyPrivateDiagnosticRootFactory>();
            services.AddSingleton<AquavelleDesktopLifecycleService>();
            // Cloud credentials use the OS store; the established desktop workspace DB remains explicitly unencrypted.
            services.AddInfrastructure(identity.DatabasePath);
        };
        return BuildAvaloniaApp(identity).StartWithClassicDesktopLifetime(launch.ForwardedArguments);
    }

    internal static DesktopStorageSelection ResolveDesktopLaunch(
        string[] args,
        Func<LocalStorageIdentity, LocalStorageIdentity>? identityScopeOverride = null)
    {
        var launch = LocalStorageIdentity.ResolveDesktopArguments(args);
        return identityScopeOverride is null
            ? launch
            : new DesktopStorageSelection(identityScopeOverride(launch.Identity), launch.ForwardedArguments);
    }

    // The actual existing-profile caller creates this receiver/FullTask before cold options.
    // No call from Main is fabricated until its real SQL/domain/writer/native services are supplied.
    internal static DesktopOriginalLoop PrepareExistingProfileLoop(LocalStorageIdentity storage, string[] args,
        object originalOwner, object originalInstance, ulong bindingVersion,
        Action<IServiceCollection> actualContinuingServices, Action actualOuterProviderDisposalPolicy,
        int laterFailureCapacity) => new(storage, args, originalOwner, originalInstance, bindingVersion,
            actualContinuingServices, actualOuterProviderDisposalPolicy, laterFailureCapacity);

    internal static int RunOriginalDesktopLoop(DesktopOriginalLoop original) => original.RunOnce();

    internal static InnvtAppIdentity CreateAppIdentity(LocalStorageIdentity storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        var isDevelopment = string.Equals(storage.Channel, "development", StringComparison.Ordinal);
        var applicationId = isDevelopment
            ? $"com.innvt.aquavelle.development.{storage.Profile}"
            : "com.innvt.aquavelle";
        return new InnvtAppIdentity(
            brandId: "aquavelle",
            displayName: "Aquavelle",
            applicationId: applicationId,
            keychainService: storage.CredentialService);
    }

    internal static int RunOriginalAvaloniaLoop(LocalStorageIdentity storage, string[] args, DesktopOriginalLoop original)
    {
        App.PlatformServiceRegistration = original.ActualContinuingServices;
        var identity = CreateAppIdentity(storage);
        return AppBuilder.Configure<App>(() =>
        {
            var app = new App
            {
                StorageIdentity = storage, OriginalDesktopLoop = original.Producer,
                OriginalDesktopOuterProviderEligibility = original.CheckOriginalOuterProviderEligibility
            };
            InnvtDesktopBootstrap.ConfigureApplicationIdentity(app, identity);
            original.ReceiveOriginalAppOnce(app); // Retain before any App/DI framework initialization.
            return app;
        }).UsePlatformDetect()
            .With(new MacOSPlatformOptions { DisableSetProcessName = false })
            .WithInterFont()
            .LogToTrace()
            .StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(LocalStorageIdentity.Default);

    private static AppBuilder BuildAvaloniaApp(LocalStorageIdentity storage) =>
        InnvtDesktopBootstrap.Build<App>(
            CreateAppIdentity(storage),
            configureBuilder: builder => builder.AfterSetup(appBuilder =>
            {
                if (appBuilder.Instance is App app)
                    app.StorageIdentity = storage;
            }),
            options: new InnvtDesktopBootstrapOptions(EnableTraceLogging: true));
}
