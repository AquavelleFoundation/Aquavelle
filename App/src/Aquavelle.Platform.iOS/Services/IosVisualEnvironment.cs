// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Presentation.Preferences;
using CoreFoundation;
using Foundation;
using UIKit;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Platform.iOS.Presentation;

namespace Aquavelle.Platform.iOS.Services;

public sealed class IosVisualEnvironment : SystemVisualEnvironment
{
    private readonly List<NSObject> _activityObservers = [];
    public IosVisualEnvironment() : this(new IosSystemPresentationPreferencesSource(), ownsSource: true) { }
    public IosVisualEnvironment(ISystemPresentationPreferencesSource source, bool ownsSource = false)
        : base(source, ownsSource)
    {
        try
        {
            _activityObservers.Add(UIApplication.Notifications.ObserveDidBecomeActive((_, _) => SetActive(true)));
            _activityObservers.Add(UIApplication.Notifications.ObserveWillResignActive((_, _) => SetActive(false)));
            Initialize();
        }
        catch (Exception error) { FailInitialization(error); }
    }

    protected override string Describe(SystemPresentationPreferencesSnapshot system) =>
        system is { ReducedMotion: not null, ReducedTransparency: not null, HighContrast: not null }
            ? Aquavelle.UI.Localization.AppText.Get("ui.native.ios.reduce.motion.reduce.transparency.and.increased.contrast.are.honored.automatically") : "";

    protected override void ReleaseNativeSubscriptions()
    {
        void Release() => DisposeOwnedSubscriptions(_activityObservers);
        if (NSThread.IsMain) Release();
        else DispatchQueue.MainQueue.DispatchAsync(Release);
    }
}
