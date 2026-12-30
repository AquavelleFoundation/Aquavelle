// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Features.Home;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Features.Profile;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Controls;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI;

public sealed class ViewLocator : IDataTemplate
{
    static ViewLocator() => WorkspaceShell.EnsureExpanderContentRealization();

    public Control? Build(object? param) => param switch
    {
        null => null,
        HomeViewModel => new HomeView(),
        LocalProfileViewModel => new ProfileView(),
        AppearanceViewModel => new AppearanceView(),
        ProfileHubViewModel => new ProfileHubView(),
        AboutViewModel => new AboutView(),
        DocumentsViewModel feature => Connected(feature, new DocumentsView()),
        CommunityViewModel feature => Connected(feature, new CommunityView()),
        DiscoveryViewModel feature => Connected(feature, new DiscoveryView()),
        ConnectedAssistantViewModel feature => Connected(feature, new ConnectedAssistantView()),
        CloudProjectsViewModel feature => Connected(feature, new CloudProjectsView()),
        ModerationViewModel feature => Connected(feature, new ModerationView()),
        LocalWorkspaceViewModel => new LocalWorkspaceView(),
        WorkspaceRecoveryViewModel => new WorkspaceRecoveryView(),
        LanguageViewModel => new LanguageView(),
        FeatureHubViewModel => new FeatureHubView(),
        _ => new TextBlock { Text = Aquavelle.UI.Localization.AppText.Get("ui.this.view.is.unavailable") }
    };

    // Actual product constructors/declarations only; Shell retains the common receiver before selection.
    internal static Action<PresentationTemplatePublication<object>>? CreateOwnedModule(object source) => source switch
    {
        HomeViewModel => BuildHomeFixedActions,
        FeatureHubViewModel => BuildFeatureHub,
        ProfileHubViewModel => BuildProfileHub,
        CloudProjectsViewModel => BuildCloudProjects,
        DiscoveryViewModel => BuildDiscovery,
        ConnectedAssistantViewModel => BuildConnectedAssistant,
        DocumentsViewModel => BuildDocumentsFixed,
        CommunityViewModel => BuildCommunityFixed,
        ModerationViewModel => BuildModerationFixed,
        LocalProfileViewModel => ClosedModule<LocalProfileViewModel, ProfileView>(
            () => new ProfileView(), view => view.GetCommandTargetDeclarations()),
        LocalWorkspaceViewModel => ClosedModule<LocalWorkspaceViewModel, LocalWorkspaceView>(
            () => new LocalWorkspaceView(), view => view.GetCommandTargetDeclarations()),
        WorkspaceRecoveryViewModel => ClosedModule<WorkspaceRecoveryViewModel, WorkspaceRecoveryView>(
            () => new WorkspaceRecoveryView(), view => view.GetCommandTargetDeclarations()),
        LanguageViewModel => ClosedModule<LanguageViewModel, LanguageView>(
            () => new LanguageView(), view => view.GetCommandTargetDeclarations()),
        AppearanceViewModel => AppearanceView.BuildOwned,
        _ => null
    };

    // A product construction recipe, not a lifetime owner: the original common Build owns every callback.
    private static Action<PresentationTemplatePublication<object>> ClosedModule<TSource, TView>(
        Func<TView> constructClosedView,
        Func<TView, (Button Target, Func<TSource, System.Windows.Input.ICommand?> ReadCommand,
            Func<TSource, object?> ReadParameter)[]> readTargets)
        where TSource : class where TView : UserControl => publication =>
    {
        BuildClosedView<object, TSource, TView>(publication, constructClosedView, readTargets);
    };

    private static void BuildHomeFixedActions(PresentationTemplatePublication<object> publication)
    {
        var view = BuildClosedView<object, HomeViewModel, HomeView>(publication,
            () => new HomeView(), current =>
            {
                current.PrepareOwnedStreamPosition(); // Before this same Home publishes its original source.
                return current.GetFixedCommandTargetDeclarations();
            });
        if (view is null) return;
        var source = (HomeViewModel)publication.OriginalSource;
        // Pure constructor-owned presence; null is an honest empty position, not Build(null) or a dummy child.
        if (!source.HasStream) return;
        var child = publication.BeginChild<DocumentsViewModel>(view.StreamPlaceholder, PresentationCommandRole.Primary);
        var stream = source.Stream; // Actual nullable getter only after retained child acquisition.
        if (stream is null) throw new InvalidOperationException("The original Home Stream association changed.");
        child.Build(stream, actual => BuildDocuments(actual, () => view.OwnedStreamView,
            view.OwnedStreamHost, view.RetireOwnedStreamInputBindings));
    }

    private static void BuildFeatureHub(PresentationTemplatePublication<object> publication)
    {
        var view = BuildClosedView<object, FeatureHubViewModel, FeatureHubView>(publication,
            () => new FeatureHubView(), _ => []);
        if (view is null) return;
        var source = (FeatureHubViewModel)publication.OriginalSource;
        // This is the original immutable row roster, not template discovery or a new owner.
        for (var index = 0; index < source.Shortcuts.Count; index++)
        {
            var placeholder = new ExplicitTemplatePresenter { DataContext = null };
            view.ShortcutRowsHost.Children.Add(placeholder);
            // Retain the actual child before reading this original indexed row.
            var child = publication.BeginChild<FeatureShortcut>(placeholder, PresentationCommandRole.Primary);
            var shortcut = source.Shortcuts[index];
            if (!child.Build(shortcut, actual =>
            {
                BuildClosedView<FeatureShortcut, FeatureShortcut, FeatureShortcutView>(actual,
                    () => new FeatureShortcutView(), current => current.GetCommandTargetDeclarations());
            })) return;
        }
    }

    private static void BuildCloudProjects(PresentationTemplatePublication<object> publication)
    {
        // The actual parent owns this source-closed logical placeholder before the child source getter.
        var root = new Border { DataContext = null };
        if (!publication.OwnView(root)) return;
        var placeholder = new ExplicitTemplatePresenter { DataContext = null };
        root.Child = placeholder;
        if (!publication.PublishDataContext()) return;
        var child = publication.BeginChild<CloudProjectsViewModel>(placeholder, PresentationCommandRole.Primary);
        var original = (CloudProjectsViewModel)publication.OriginalSource;
        child.Build(original, actual => BuildConnectedView(actual, original,
            () => new CloudProjectsView(), current => current.GetCommandTargetDeclarations(),
            "The closed project view has no content presenter."));
        // The child factory returns inside the parent Build, before parent attachment.
    }

    private static void BuildDiscovery(PresentationTemplatePublication<object> publication) =>
        BuildReviewedConnectedModule<object, DiscoveryViewModel, DiscoveryView>(publication,
            () => new DiscoveryView(), view => view.GetCommandTargetDeclarations(),
            view => view.ReviewPlaceholder, source => source.Review);

    private static void BuildConnectedAssistant(PresentationTemplatePublication<object> publication) =>
        BuildReviewedConnectedModule<object, ConnectedAssistantViewModel, ConnectedAssistantView>(publication,
            () => new ConnectedAssistantView(), view => view.GetCommandTargetDeclarations(),
            view => view.ReviewPlaceholder, source => source.Review);

    // Grove templates and Moderation Accepted inputs retain their original raw owners.
    // Documents mutable tutorial rows join their original source-before collection publisher.
    private static void BuildDocumentsFixed(PresentationTemplatePublication<object> publication) =>
        BuildDocuments(publication, () => new DocumentsView());

    // One original Documents renderer/recipe for top-level and genuinely parent-retained Home sources.
    private static void BuildDocuments<TPublished>(PresentationTemplatePublication<TPublished> publication,
        Func<DocumentsView> constructClosedView, ConnectedContextHost? retainedClosedHost = null,
        Action? retireOriginalHostInputs = null) where TPublished : class =>
        BuildReviewedConnectedModule<TPublished, DocumentsViewModel, DocumentsView>(publication,
            constructClosedView, view => view.PrepareOwnedCommandTargets(),
            view => view.ReviewPlaceholder, source => source.Review, view => RequireSourceClosedLeaf(view.OwnedReview),
            BuildTutorialRows, retainedClosedHost, retireOriginalHostInputs);

    private static void BuildTutorialRows(PresentationTemplatePublication<DocumentsViewModel> parent,
        DocumentsViewModel source, DocumentsView view)
    {
        var child = parent.BeginChild<DocumentsViewModel>(view.TutorialRowsPlaceholder, PresentationCommandRole.Primary);
        child.Build(source, rowsPublication =>
        {
            var host = new StackPanel { DataContext = null };
            if (!rowsPublication.OwnView(host) || !rowsPublication.PublishDataContext()) return;
            // Only now read the original mutable roster/cohort; never call legacy IDataTemplate.Build.
            var (rows, cohort) = source.CaptureTutorialRows();
            for (var index = 0; index < rows.Count; index++)
            {
                var position = index;
                var placeholder = new ExplicitTemplatePresenter { DataContext = null };
                host.Children.Add(placeholder);
                var rowChild = rowsPublication.BeginChild<Aquavelle.Platform.Contracts.TutorialStepDto>(placeholder,
                    PresentationCommandRole.Primary); // Actual retained child BEFORE the indexed getter.
                var row = rows[position];
                if (!source.IsCurrentTutorialRow(rows, cohort, position, row))
                    throw new InvalidOperationException("The original tutorial roster changed during construction.");
                if (!rowChild.Build(row, actual =>
                {
                    var card = new TutorialStepRowView();
                    if (!actual.OwnView(card)) return;
                    foreach (var (target, command, parameter) in card.PrepareOwnedTargets(source, rows, cohort, position))
                    {
                        MaterializeVisualChain(card, target);
                        if (!actual.BindButton(target, command, parameter)) return;
                    }
                    actual.PublishDataContext();
                    WorkspaceShell.RegisterAvailabilityRefresh(card, actual.TryComplete);
                })) return;
            }
            if (rows.Count != 0 && !source.IsCurrentTutorialRows(rows, cohort))
                throw new InvalidOperationException("The original tutorial roster retired before its factory returned.");
        });
    }

    private static void BuildCommunityFixed(PresentationTemplatePublication<object> publication) =>
        BuildReviewedConnectedModule<object, CommunityViewModel, CommunityView>(publication,
            () => new CommunityView(), view => view.PrepareOwnedCommandTargets(),
            view => view.ReviewPlaceholder, source => source.Review, view => RequireSourceClosedLeaf(view.OwnedReview),
            (actual, source, view) =>
            {
                var child = actual.BeginChild<PeoplePickerViewModel>(view.PeoplePlaceholder, PresentationCommandRole.Primary);
                var originalView = RequireSourceClosedLeaf(view.OwnedPeople);
                var picker = source.People; // Constructor-owned get-only association, after retained child.
                child.Build(picker, owned => BuildClosedView<PeoplePickerViewModel, PeoplePickerViewModel, PeoplePickerView>(owned,
                    () => originalView, current => current.PrepareOwnedCommandTargets()));
            });

    private static void BuildModerationFixed(PresentationTemplatePublication<object> publication)
    {
        var root = new Border { DataContext = null };
        if (!publication.OwnView(root)) return;
        var placeholder = new ExplicitTemplatePresenter { DataContext = null };
        root.Child = placeholder;
        if (!publication.PublishDataContext()) return;
        var child = publication.BeginChild<ModerationViewModel>(placeholder, PresentationCommandRole.Primary);
        var original = (ModerationViewModel)publication.OriginalSource;
        child.Build(original, actual =>
        {
            var view = BuildConnectedView(actual, original, () => new ModerationView(),
                current => current.PrepareOwnedCommandTargets(), "The closed moderation view has no content presenter.");
            if (view is null) return;
            BuildModerationProofRows(actual, original, view);
            // Null is an honest empty position. This pure presence branch is under the retained parent,
            // never an admission grant or a dummy source for an unbuilt child.
            if (original.HasAssociatedReview)
            {
                var reviewChild = actual.BeginChild<ActionReviewViewModel>(view.ReviewPlaceholder, PresentationCommandRole.Primary);
                var review = original.Review; // Actual nonnull source getter follows retained child acquisition.
                if (review is null || !ReferenceEquals(review.Session, original.Session))
                    throw new InvalidOperationException("The original moderation review association changed.");
                void RequireOriginalReview(ActionReviewViewModel source)
                {
                    if (!ReferenceEquals(source, review) || !ReferenceEquals(original.Review, source)
                        || !ReferenceEquals(source.Session, original.Session))
                        throw new InvalidOperationException("The original moderation review association changed.");
                }
                if (!reviewChild.Build(review, owned =>
                {
                    BuildClosedView<ActionReviewViewModel, ActionReviewViewModel, ActionReviewView>(owned,
                        () => { RequireOriginalReview(review); return RequireSourceClosedLeaf(view.OwnedReview); },
                        current =>
                        {
                            RequireOriginalReview(review);
                            return current.PrepareOwnedCommandTargets(retireOriginalDataContextBinding: true)
                                .Select(target => (target.Target,
                                    ReadCommand: (Func<ActionReviewViewModel, System.Windows.Input.ICommand?>)(source =>
                                    { RequireOriginalReview(source); return target.ReadCommand(source); }),
                                    ReadParameter: (Func<ActionReviewViewModel, object?>)(source =>
                                    { RequireOriginalReview(source); return target.ReadParameter(source); }))).ToArray();
                        });
                })) return;
            }
            var nested = actual.BeginChild<IngestionReviewViewModel>(view.IngestionPlaceholder, PresentationCommandRole.Primary);
            var originalView = RequireSourceClosedLeaf(view.OwnedIngestion);
            var ingestion = original.Ingestion; // Constructor-owned get-only association, after retained child.
            nested.Build(ingestion, owned => BuildClosedView<IngestionReviewViewModel, IngestionReviewViewModel, IngestionReviewView>(owned,
                () => originalView, current => current.PrepareOwnedCommandTargets()));
        });
    }

    private static void BuildModerationProofRows(PresentationTemplatePublication<ModerationViewModel> parent,
        ModerationViewModel source, ModerationView view)
    {
        var list = view.OwnedProofRows;
        var (rows, cohort) = source.CaptureProofRows();
        var count = rows.Count;
        for (var index = 0; index < count; index++)
        {
            var position = index;
            var placeholder = list.AddOwnedPosition(position, count);
            var child = parent.BeginChild<ListingProofReviewChoice>(placeholder, PresentationCommandRole.Primary);
            var choice = rows[position]; // Exact original getter only after actual retained child.
            if (!source.IsCurrentProofRow(rows, cohort, position, choice))
                throw new InvalidOperationException("The original proof roster changed during construction.");
            list.ReceiveOwnedChoice(position, choice);
            if (!child.Build(choice, actual =>
            {
                var card = new ListingProofRowView();
                if (!actual.OwnView(card)) return;
                var target = card.PrepareOwnedTarget(source, rows, cohort, position);
                MaterializeVisualChain(card, target.Target);
                if (actual.BindButton(target.Target, target.Command, target.Parameter))
                {
                    actual.PublishDataContext();
                    WorkspaceShell.RegisterAvailabilityRefresh(card, actual.TryComplete);
                }
            })) return;
        }
        if (!source.IsCurrentProofRows(rows, cohort))
            throw new InvalidOperationException("The original proof roster retired before its factory returned.");
        list.CompleteOwnedPositions(); // Every real child factory returned inside the parent's Build.
        if (!source.IsCurrentProofRows(rows, cohort))
            throw new InvalidOperationException("Native proof selection publication superseded the original roster.");
    }

    private static TView RequireSourceClosedLeaf<TView>(TView original) where TView : Control
    {
        if (original.DataContext is not null || original.Parent is not null)
            throw new InvalidOperationException("The retained original leaf is no longer source-closed and unparented.");
        // OwnView additionally validates visual/native ancestry and original root freshness before mutation.
        return original;
    }

    // Structural preparation on a freshly owned source-null parent only. Its fields retain both
    // the exact original leaf and placeholder before the first borrowed collection/content setter.
    internal static void ReplaceSourceClosedLeaf(Control original, ExplicitTemplatePresenter placeholder)
    {
        if (original.DataContext is not null || placeholder.DataContext is not null || placeholder.Parent is not null)
            throw new InvalidOperationException("Supply the actual source-closed original leaf and fresh placeholder.");
        if (original.Parent is Panel panel)
        {
            var index = panel.Children.IndexOf(original);
            if (index < 0) throw new InvalidOperationException("The original leaf position changed.");
            panel.Children[index] = placeholder;
        }
        else if (original.Parent is ContentControl content && ReferenceEquals(content.Content, original))
            content.Content = placeholder;
        else throw new InvalidOperationException("The original leaf has no supported retained parent position.");
    }

    // Product constructors/readers over the existing common owner, not another lifecycle policy.
    private static void BuildReviewedConnectedModule<TPublished, TFeature, TView>(PresentationTemplatePublication<TPublished> publication,
        Func<TView> constructClosedView,
        Func<TView, (Button Target, Func<TFeature, System.Windows.Input.ICommand?> ReadCommand,
            Func<TFeature, object?> ReadParameter)[]> readTargets,
        Func<TView, ExplicitTemplatePresenter> readReviewPlaceholder, Func<TFeature, ActionReviewViewModel> readReview,
        Func<TView, ActionReviewView>? readPreparedReviewView = null,
        Action<PresentationTemplatePublication<TFeature>, TFeature, TView>? buildAdditionalChildren = null,
        ConnectedContextHost? retainedClosedHost = null, Action? retireOriginalHostInputs = null)
        where TPublished : class where TFeature : ConnectedFeatureViewModel where TView : UserControl
    {
        var root = new Border { DataContext = null };
        if (!publication.OwnView(root)) return;
        var placeholder = new ExplicitTemplatePresenter { DataContext = null };
        root.Child = placeholder;
        if (!publication.PublishDataContext()) return;
        var child = publication.BeginChild<TFeature>(placeholder, PresentationCommandRole.Primary);
        var original = (TFeature)(object)publication.OriginalSource;
        child.Build(original, actual =>
        {
            var view = BuildConnectedView(actual, original, constructClosedView, readTargets,
                "The closed connected view has no content presenter.", retainedClosedHost, retireOriginalHostInputs);
            if (view is null) return;
            // Parent/source has published. Retain the actual descendant before the original Review getter.
            var reviewChild = actual.BeginChild<ActionReviewViewModel>(readReviewPlaceholder(view),
                PresentationCommandRole.Primary);
            var preparedReview = readPreparedReviewView?.Invoke(view);
            var review = readReview(original);
            if (!reviewChild.Build(review, owned =>
            {
                BuildClosedView<ActionReviewViewModel, ActionReviewViewModel, ActionReviewView>(owned,
                    () => preparedReview ?? new ActionReviewView(),
                    current => current.PrepareOwnedCommandTargets(retireOriginalDataContextBinding: preparedReview is not null));
            })) return;
            buildAdditionalChildren?.Invoke(actual, original, view);
        });
    }

    // Actual typed product constructors/declarations only; the retained common receiver and Host own all lifetime/privacy.
    private static TView? BuildConnectedView<TFeature, TView>(PresentationTemplatePublication<TFeature> publication,
        TFeature original, Func<TView> constructClosedView,
        Func<TView, (Button Target, Func<TFeature, System.Windows.Input.ICommand?> ReadCommand,
            Func<TFeature, object?> ReadParameter)[]> readTargets, string missingPresenterMessage,
        ConnectedContextHost? retainedClosedHost = null, Action? retireOriginalHostInputs = null)
        where TFeature : ConnectedFeatureViewModel where TView : UserControl
    {
        var host = retainedClosedHost ?? new ConnectedContextHost { DataContext = null };
        if (!publication.OwnView(host)) return null;
        host.RetainOwnedPublication(publication);
        retireOriginalHostInputs?.Invoke(); // Exact per-instance raw receivers, after genuine Host ownership.
        host.IsVisible = false; host.IsEnabled = false;
        var view = constructClosedView(); // Fresh/source-closed; no raw Connected() result is reused.
        host.InstallOwnedView(view); // Actual Host.View==Host.Child before descendant wrappers.
        view.ApplyTemplate();
        (view.Presenter ?? throw new InvalidOperationException(missingPresenterMessage)).UpdateChild();
        var materialized = new HashSet<Control>(ReferenceEqualityComparer.Instance) { view };
        foreach (var (target, readCommand, readParameter) in readTargets(view))
        {
            MaterializeVisualChain(view, target, materialized);
            if (!publication.BindButton(target, readCommand, readParameter)) return null;
        }
        // Remove only this fresh view's local null so the owned Host DC supplies its actual feature identity.
        view.ClearValue(Control.DataContextProperty);
        if (!host.PublishOwnedSource(publication, original, view))
        {
            var cleanup = new PresentationCleanup(); publication.Close(cleanup); cleanup.ThrowIfFailed(); return null;
        }
        WorkspaceShell.RegisterAvailabilityRefresh(host, publication.TryComplete);
        return view;
    }

    private static void BuildProfileHub(PresentationTemplatePublication<object> publication)
    {
        var view = BuildClosedView<object, ProfileHubViewModel, ProfileHubView>(publication,
            () => new ProfileHubView(), current => current.GetCommandTargetDeclarations());
        if (view is null) return;
        // Retain the original Session child BEFORE its get-only source getter.
        var sessionChild = publication.BeginChild<CloudSessionViewModel>(view.SessionPlaceholder,
            PresentationCommandRole.Primary);
        var session = ((ProfileHubViewModel)publication.OriginalSource).Session;
        if (!sessionChild.Build(session, actual =>
        {
            BuildClosedView<CloudSessionViewModel, CloudSessionViewModel, CloudSessionView>(actual,
                () => new CloudSessionView(), current => current.GetCommandTargetDeclarations());
        })) return;
        // The common parent retains this child BEFORE the actual original Local getter.
        var child = publication.BeginChild<LocalProfileViewModel>(view.LocalProfilePlaceholder,
            PresentationCommandRole.Primary);
        var local = ((ProfileHubViewModel)publication.OriginalSource).Local;
        if (!child.Build(local, actual =>
        {
            BuildClosedView<LocalProfileViewModel, LocalProfileViewModel, ProfileView>(actual,
                () => new ProfileView(), current => current.GetCommandTargetDeclarations());
        })) return;
        // Retain this exact connected child before the constructor-owned People source getter.
        var peopleChild = publication.BeginChild<PeopleViewModel>(view.PeoplePlaceholder,
            PresentationCommandRole.Primary);
        var people = ((ProfileHubViewModel)publication.OriginalSource).People;
        if (!peopleChild.Build(people, actual =>
        {
            var peopleView = BuildConnectedView(actual, people,
                () => new PeopleView(), current => current.PrepareOwnedCommandTargets(),
                "The closed People view has no content presenter.");
            if (peopleView is null) return;
            // Retain the actual source-closed position before the constructor-owned Picker getter.
            var pickerChild = actual.BeginChild<PeoplePickerViewModel>(peopleView.PickerPlaceholder,
                PresentationCommandRole.Primary);
            var originalView = RequireSourceClosedLeaf(peopleView.OwnedPicker);
            var picker = people.Picker;
            pickerChild.Build(picker, owned => BuildClosedView<PeoplePickerViewModel, PeoplePickerViewModel, PeoplePickerView>(owned,
                () => originalView, current => current.PrepareOwnedCommandTargets()));
        })) return;
        var weatherChild = publication.BeginChild<WeatherViewModel>(view.WeatherPlaceholder,
            PresentationCommandRole.Primary);
        var weather = ((ProfileHubViewModel)publication.OriginalSource).Weather;
        if (!weatherChild.Build(weather, actual => BuildConnectedView(actual, weather,
            () => new WeatherView(), current => current.GetCommandTargetDeclarations(),
            "The closed Weather view has no content presenter."))) return;
        // All exact child factories returned before the common parent may attach the Hub.
    }

    // Product constructors/readers only. One recipe serves top-level and explicitly owned child sources.
    private static TView? BuildClosedView<TPublished, TSource, TView>(
        PresentationTemplatePublication<TPublished> publication,
        Func<TView> constructClosedView,
        Func<TView, (Button Target, Func<TSource, System.Windows.Input.ICommand?> ReadCommand,
            Func<TSource, object?> ReadParameter)[]> readTargets)
        where TPublished : class where TSource : class where TView : UserControl
    {
        var view = constructClosedView(); // Fresh, unparented and source-closed.
        if (!publication.OwnView(view)) return null;
        view.ApplyTemplate();
        (view.Presenter ?? throw new InvalidOperationException("The closed module view has no content presenter."))
            .UpdateChild(); // Materialize this source-closed UserControl before descendant target admission.
        var materialized = new HashSet<Control>(ReferenceEqualityComparer.Instance) { view };
        foreach (var (target, readCommand, readParameter) in readTargets(view))
        {
            MaterializeVisualChain(view, target, materialized);
            if (!publication.BindButton(target,
                original => readCommand((TSource)(object)original),
                original => readParameter((TSource)(object)original))) return null;
        }
        if (view is not (ProfileHubView or HomeView))
            WorkspaceShell.RegisterAvailabilityRefresh(view, publication.TryComplete);
        return publication.PublishDataContext() ? view : null;
    }

    internal static void MaterializeVisualChain(Control root, Control target) =>
        MaterializeVisualChain(root, target, materialized: null);

    internal static void MaterializeVisualChain(Control root, Control target, HashSet<Control>? materialized)
    {
        var chain = new List<Control>();
        for (ILogical? current = target.GetLogicalParent(); current is not null; current = current.GetLogicalParent())
        {
            if (current is Control control) chain.Add(control);
            if (ReferenceEquals(current, root)) break;
        }
        if (chain.Count == 0 || !ReferenceEquals(chain[^1], root)) return;
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            if (materialized is not null && !materialized.Add(chain[i])) continue;
            if (chain[i] is TemplatedControl templated)
            {
                if (templated is Expander && templated.Theme is null)
                {
                    var variant = templated.ActualThemeVariant;
                    if ((templated.TryFindResource(typeof(Expander), variant, out var resource)
                        || Avalonia.Application.Current?.TryFindResource(typeof(Expander), variant, out resource) == true)
                        && resource is ControlTheme theme)
                        templated.Theme = theme;
                }
                templated.ApplyStyling();
                templated.ApplyTemplate();
            }
            if (chain[i] is ContentControl content) content.Presenter?.UpdateChild();
        }
    }

    private static Control Connected(ConnectedFeatureViewModel feature, Control view)
    {
        view.DataContext = feature;
        return new ConnectedContextHost { Feature = feature, View = view, DataContext = feature };
    }

    public bool Match(object? data) => data is HomeViewModel or LocalProfileViewModel or AppearanceViewModel or ProfileHubViewModel or DocumentsViewModel
        or AboutViewModel or CommunityViewModel or DiscoveryViewModel or ConnectedAssistantViewModel or LocalWorkspaceViewModel
        or CloudProjectsViewModel or ModerationViewModel or WorkspaceRecoveryViewModel or LanguageViewModel or FeatureHubViewModel;
}
