// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.Presentation.Preferences;

/// <summary>Product fallback/guidance projection over the one shared host admission implementation.</summary>
public abstract class SystemVisualEnvironment : SystemPresentationPreferencesPresenter<string>, IVisualEnvironment
{
    private readonly ConditionalWeakTable<SystemPresentationPreferencesState<string>, VisualEnvironmentSnapshot> _snapshots = new();

    protected SystemVisualEnvironment(ISystemPresentationPreferencesSource source, bool ownsSource)
        : base(source, "", ownsSource) { }

    protected override bool DeduplicateUnchangedSourceNotifications => true;

    // Pure per-state cached compatibility: no native query, resource lookup or separate callback protocol.
    public new VisualEnvironmentSnapshot Snapshot => _snapshots.GetValue(base.Snapshot, static state =>
        new(state.Preferences.ReducedMotion ?? false, state.Preferences.ReducedTransparency ?? false,
            state.Preferences.HighContrast ?? false, state.IsActive, state.Presentation)
        { IsObservationCurrent = state.IsObservationCurrent });

    protected override string ProjectPresentation(SystemPresentationPreferencesSnapshot system, bool onUi) =>
        onUi ? Describe(system) : "";

    protected abstract string Describe(SystemPresentationPreferencesSnapshot system);
}
