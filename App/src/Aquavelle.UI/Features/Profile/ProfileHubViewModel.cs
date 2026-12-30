// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Features.Connected;
using CommunityToolkit.Mvvm.Input;
namespace Aquavelle.UI.Features.Profile;
public sealed class ProfileHubViewModel(
    LocalProfileViewModel local,
    CloudSessionViewModel session,
    PeopleViewModel people,
    WeatherViewModel weather,
    Func<string, bool> navigate,
    Action? openBackupPreferences = null,
    Action? openWhatsNew = null,
    Action? openTerms = null)
{
    public LocalProfileViewModel Local { get; } = local;
    public CloudSessionViewModel Session { get; } = session;
    public PeopleViewModel People { get; } = people;
    public WeatherViewModel Weather { get; } = weather;
    public bool HasOnboardingReentry { get; } = openBackupPreferences is not null || openWhatsNew is not null || openTerms is not null;
    public IRelayCommand OpenWorkspaceCommand { get; } = new RelayCommand(() => navigate("workspace"));
    public IRelayCommand OpenProjectsCommand { get; } = new RelayCommand(() => navigate("projects"));
    public IRelayCommand OpenModerationCommand { get; } = new RelayCommand(() => navigate("moderation"));
    public IRelayCommand OpenRecoveryCommand { get; } = new RelayCommand(() => navigate("recovery"));
    public IRelayCommand OpenAppearanceCommand { get; } = new RelayCommand(() => navigate("appearance"));
    public IRelayCommand OpenAboutCommand { get; } = new RelayCommand(() => navigate("about"));
    public IRelayCommand OpenLanguageCommand { get; } = new RelayCommand(() => navigate("language"));
    public IRelayCommand OpenBackupPreferencesCommand { get; } = new RelayCommand(() => openBackupPreferences?.Invoke(), () => openBackupPreferences is not null);
    public IRelayCommand OpenWhatsNewCommand { get; } = new RelayCommand(() => openWhatsNew?.Invoke(), () => openWhatsNew is not null);
    public IRelayCommand OpenTermsCommand { get; } = new RelayCommand(() => openTerms?.Invoke(), () => openTerms is not null);
}
