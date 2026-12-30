// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Presentation.Preferences;

public enum AppearanceMode { System, Light, Dark }
public enum MaterialMode { Glass, Solid }

public sealed record PresentationPreferences(
    AppearanceMode Appearance = AppearanceMode.System,
    MaterialMode Material = MaterialMode.Glass,
    bool ReduceMotion = false,
    bool ShowCompanion = true,
    int Version = 1);

public interface IPresentationPreferenceStore
{
    Task<PresentationPreferences> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default);
}
