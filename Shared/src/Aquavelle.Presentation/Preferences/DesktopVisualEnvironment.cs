// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Platform.Desktop.Presentation;

namespace Aquavelle.Presentation.Preferences;

/// <summary>Combines cached desktop observations with Aquavelle's activity and guidance.</summary>
public sealed class DesktopVisualEnvironment : SystemVisualEnvironment
{
    public DesktopVisualEnvironment() : this(new DesktopSystemPresentationPreferencesSource(), ownsSource: true) { }
    public DesktopVisualEnvironment(ISystemPresentationPreferencesSource source, bool ownsSource = false)
        : base(source, ownsSource) => Initialize();

    protected override string Describe(SystemPresentationPreferencesSnapshot system)
    {
        if (OperatingSystem.IsMacOS() && system is { ReducedMotion: not null, ReducedTransparency: not null, HighContrast: not null })
            return Aquavelle.Presentation.Localization.PresentationText.Get("shared.macos.motion.transparency.and.contrast.preferences.are.refreshed.when.this.window.becomes.active");
        if (OperatingSystem.IsWindows() && (system.ReducedMotion is not null || system.HighContrast is not null))
            return system is { ReducedMotion: not null, HighContrast: not null }
                ? Aquavelle.Presentation.Localization.PresentationText.Get("shared.windows.animation.and.high.contrast.settings.are.refreshed.when.this.window.becomes.active")
                : Aquavelle.Presentation.Localization.PresentationText.Get("shared.some.windows.effect.preferences.are.unavailable.use.reduce.motion.and.solid.for.a");
        return "";
    }
}
