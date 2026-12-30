// SPDX-License-Identifier: MPL-2.0
using CommunityToolkit.Mvvm.Input;

namespace Aquavelle.UI.Shell;

public sealed record FeatureShortcut(string Label, string Description, string IconId, IRelayCommand OpenCommand)
{
    public bool UsesCompanionMark { get; init; }
}
public sealed class FeatureHubViewModel(string guidance, FeatureShortcut[] shortcuts)
{
    public string Guidance { get; } = guidance;
    // The original row/command references are retained, but callers cannot replace membership
    // through either the supplied array or a cast of this genuinely read-only exposure.
    public IReadOnlyList<FeatureShortcut> Shortcuts { get; } = Array.AsReadOnly((FeatureShortcut[])shortcuts.Clone());
}
