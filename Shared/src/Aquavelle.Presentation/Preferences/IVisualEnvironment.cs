// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Presentation.Preferences;

public sealed record VisualEnvironmentSnapshot(bool ReduceMotion = false, bool ReduceTransparency = false,
    bool HighContrast = false, bool IsActive = true,
    string Description = "")
{
    /// <summary>Current producer observation, or an explicitly selected manual fallback policy.</summary>
    /// <remarks>This descriptive policy input does not authenticate native capability or grant effects.</remarks>
    public bool IsObservationCurrent { get; init; }
}

public interface IVisualEnvironment
{
    VisualEnvironmentSnapshot Snapshot { get; }
    event EventHandler? Changed;
    void Refresh();
    void SetActive(bool active);
}

/// <summary>Honest fallback for a platform without an accessibility adapter. Motion is finite and opt-out.</summary>
public sealed class ManualVisualEnvironment : IVisualEnvironment
{
    // The declared manual policy is settled; this is not a native observation receipt.
    public VisualEnvironmentSnapshot Snapshot { get; private set; } = new() { IsObservationCurrent = true };
    public event EventHandler? Changed;
    public void Refresh() => Changed?.Invoke(this, EventArgs.Empty);
    public void SetActive(bool active)
    {
        Snapshot = Snapshot with { IsActive = active };
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
