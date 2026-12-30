// SPDX-License-Identifier: MPL-2.0
using Android.App;
using Android.Content.PM;
using Android.Content.Res;
using Android.Content;
using Android.OS;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Platform.Android.Media;
using Aquavelle.Platform.Android.Services;
using Aquavelle.UI;
using Aquavelle.Presentation.Preferences;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Platform.Android.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Aquavelle.Platform.Android;

[Activity(
    Label = "Aquavelle",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@mipmap/ic_launcher",
    RoundIcon = "@mipmap/ic_launcher",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    Exported = true,
    // Keep the complete size-change set on the original Avalonia configuration path.
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize
        | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout
        | ConfigChanges.UiMode | ConfigChanges.FontScale)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataScheme = "com.innvt.aquavelle")]
public sealed class MainActivity : AvaloniaMainActivity
{
    private static WeakReference<MainActivity>? _activeActivity;
    private AndroidApp? AppHost => Application as AndroidApp;

    internal static MainActivity? GetActiveActivity()
    {
        if (_activeActivity is not { } reference || !reference.TryGetTarget(out var activity)
            || activity.IsFinishing || activity.IsDestroyed) return null;
        return activity;
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        _activeActivity = new(this);
        base.OnCreate(savedInstanceState);
        ReceiveAuthorizationCallback(Intent);
        AppHost?.WindowRegions?.Refresh(this);
    }
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        ReceiveAuthorizationCallback(intent);
    }
    private static void ReceiveAuthorizationCallback(Intent? intent)
    {
        if (intent?.Action == global::Android.Content.Intent.ActionView && Uri.TryCreate(intent.DataString, UriKind.Absolute, out var callback))
            AuthorizationCallbackBroker.Complete(callback);
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        AppHost?.Accessibility?.NotifyFontScaleChanged();
        AppHost?.VisualEnvironment?.Refresh();
        AppHost?.WindowRegions?.Refresh(this);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _activeActivity = new(this);
        AppHost?.VisualEnvironment?.SetActive(true);
        AppHost?.WindowRegions?.Refresh(this);
    }
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus && ReferenceEquals(GetActiveActivity(), this))
            AppHost?.WindowRegions?.Refresh(this);
    }
    protected override void OnPause()
    {
        if (ReferenceEquals(GetActiveActivity(), this)) AppHost?.VisualEnvironment?.SetActive(false);
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        if (_activeActivity is { } reference && reference.TryGetTarget(out var current) && ReferenceEquals(current, this))
        {
            _activeActivity = null;
            AppHost?.VisualEnvironment?.SetActive(false);
            AppHost?.WindowRegions?.Refresh(null);
        }
        base.OnDestroy();
    }
}

/// <summary>One application composition; recreated activities receive fresh controls from the main-view factory.</summary>
[global::Android.App.ApplicationAttribute]
public sealed class AndroidApp : AvaloniaAndroidApplication<App>
{
    internal AndroidAccessibilityService? Accessibility { get; private set; }
    internal AndroidVisualEnvironment? VisualEnvironment { get; private set; }
    internal AndroidWindowRegionSnapshotSource? WindowRegions { get; private set; }

    public AndroidApp(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer) { }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        App.PlatformServiceRegistration = services =>
        {
            var context = global::Android.App.Application.Context;
            services.AddSingleton<ISecureStorageService>(new AndroidSecureStorageService(context));
            // Resolve the current activity at the action boundary; never retain a destroyed first activity.
            services.AddSingleton<IMediaPlayback>(_ => new AndroidMediaPlayback(MainActivity.GetActiveActivity));
            Accessibility = new AndroidAccessibilityService(context);
            services.AddSingleton<IAccessibilityService>(Accessibility);
            VisualEnvironment = new AndroidVisualEnvironment(context);
            services.AddSingleton<IVisualEnvironment>(VisualEnvironment);
            WindowRegions = new AndroidWindowRegionSnapshotSource();
            services.AddSingleton<IWindowRegionSnapshotSource>(WindowRegions);
            services.AddInfrastructure(DatabasePathProvider.GetDefaultDatabasePath(), useEncryption: true,
                initializeNativeProvider: AndroidSqlCipherProvider.Initialize);
        };
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }

    internal static bool TryCreateNativeProfileImageHandle(
        global::Android.Content.Context context,
        OperationLocalExceptionKeeper keeper,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AndroidProfileNativeImageHandle? handle,
        out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(keeper);

        if (!AndroidProfileNativeSupplier.TryResolvePackagedLibraryPath(
                context,
                out var exactLibraryPath,
                out errorMessage))
        {
            handle = null;
            return false;
        }

        try
        {
            handle = AndroidProfileNativeSupplier.CreateImageHandle(exactLibraryPath, keeper);
            errorMessage = null;
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            handle = null;
            errorMessage = exception.Message;
            return false;
        }
    }
}
