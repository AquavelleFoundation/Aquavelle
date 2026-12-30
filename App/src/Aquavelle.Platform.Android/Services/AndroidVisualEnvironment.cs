// SPDX-License-Identifier: MPL-2.0
using Android.Content;
using Aquavelle.Presentation.Preferences;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Platform.Android.Presentation;

namespace Aquavelle.Platform.Android.Services;

public sealed class AndroidVisualEnvironment : SystemVisualEnvironment
{
    public AndroidVisualEnvironment(Context context) : this(new AndroidSystemPresentationPreferencesSource(context), ownsSource: true) { }
    public AndroidVisualEnvironment(ISystemPresentationPreferencesSource source, bool ownsSource = false)
        : base(source, ownsSource) => Initialize();

    protected override string Describe(SystemPresentationPreferencesSnapshot system) => system.ReducedMotion is not null
        ? Aquavelle.UI.Localization.AppText.Get("ui.native.android.s.animation.setting.is.honored.use.solid.for.opaque.surfaces.a.system") : "";
}
