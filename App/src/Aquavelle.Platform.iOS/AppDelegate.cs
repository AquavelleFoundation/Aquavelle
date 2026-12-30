// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.iOS;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Platform.iOS.Media;
using Aquavelle.Platform.iOS.Services;
using Aquavelle.UI;
using Aquavelle.Presentation.Preferences;
using Foundation;
using Innvt.Framework.Abstractions.Presentation;
using Microsoft.Extensions.DependencyInjection;

namespace Aquavelle.Platform.iOS;

[Register("AppDelegate")]
public sealed class AppDelegate : AvaloniaAppDelegate<App>
{
    public AppDelegate() => ((IAvaloniaAppDelegate)this).Activated += OnActivated;

    private static void OnActivated(object? sender, ActivatedEventArgs args)
    {
        if (args is ProtocolActivatedEventArgs protocol && protocol.Uri.IsAbsoluteUri)
            AuthorizationCallbackBroker.Complete(protocol.Uri);
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        App.PlatformServiceRegistration = services =>
        {
            var secureStorage = new IosSecureStorageService();
            services.AddSingleton<ISecureStorageService>(secureStorage);
            services.AddSingleton<IMediaPlayback, IosMediaPlayback>();
            services.AddSingleton<ILocalProjectWatchTransport, IosLocalProjectWatchTransport>();
            services.AddSingleton<IAccessibilityService, IosAccessibilityService>();
            services.AddSingleton<IVisualEnvironment, IosVisualEnvironment>();
            services.AddSingleton<IWindowRegionSnapshotSource, IosWindowRegionSnapshotSource>();
            services.AddSingleton(_ => IosProfileNativeAdmission.ProbeAvailability(
                allowNativeProbe: IosProfileNativeAdmission.DefaultEnabled));

            services.AddInfrastructure(DatabasePathProvider.GetDefaultDatabasePath(), useEncryption: true,
                prepareDirectory: ExcludeLocalDataFromBackup);
        };

        return base.CustomizeAppBuilder(builder)
            .WithInterFont();
    }

    internal static IosProfileNativeProbeReport ProbeProfileNativeAvailability(
        bool allowNativeProbe = IosProfileNativeAdmission.DefaultEnabled) =>
        IosProfileNativeAdmission.ProbeAvailability(allowNativeProbe);

    private static void ExcludeLocalDataFromBackup(string directory)
    {
        using var url = NSUrl.FromFilename(directory);
        using var excluded = new NSNumber(true);
        if (!url.SetResource(NSUrl.IsExcludedFromBackupKey, excluded))
            throw new LocalStorageException(Aquavelle.UI.Localization.AppText.Get("ui.native.the.device.could.not.protect.local.data.from.an.incomplete.backup.your.data"));
    }
}
