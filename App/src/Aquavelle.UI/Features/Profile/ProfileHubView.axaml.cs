// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;
using Innvt.Framework.Avalonia.Controls;
namespace Aquavelle.UI.Features.Profile;
public partial class ProfileHubView : UserControl
{
    public ProfileHubView() => InitializeComponent();

    // Exact get-only original child sources, retained before each original getter.
    internal ExplicitTemplatePresenter SessionPlaceholder => SessionPresenter;
    internal ExplicitTemplatePresenter LocalProfilePlaceholder => LocalProfilePresenter;
    internal ExplicitTemplatePresenter PeoplePlaceholder => PeoplePresenter;
    internal ExplicitTemplatePresenter WeatherPlaceholder => WeatherPresenter;
    internal (Button Target, Func<ProfileHubViewModel, ICommand?> ReadCommand,
        Func<ProfileHubViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (OpenWorkspaceAction, source => source.OpenWorkspaceCommand, _ => null),
        (OpenRecoveryAction, source => source.OpenRecoveryCommand, _ => null),
        (OpenAppearanceAction, source => source.OpenAppearanceCommand, _ => null),
        (OpenLanguageAction, source => source.OpenLanguageCommand, _ => null),
        (OpenBackupPreferencesAction, source => source.OpenBackupPreferencesCommand, _ => null),
        (OpenWhatsNewAction, source => source.OpenWhatsNewCommand, _ => null),
        (OpenTermsAction, source => source.OpenTermsCommand, _ => null),
        (OpenAboutAction, source => source.OpenAboutCommand, _ => null),
        (OpenProjectsAction, source => source.OpenProjectsCommand, _ => null),
        (OpenModerationAction, source => source.OpenModerationCommand, _ => null)
    ];
}
