// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Aquavelle.Presentation.Preferences;

namespace Aquavelle.UI.Features.Home;

public sealed class HomeViewModel : ObservableObject, IDisposable
{
    public Aquavelle.UI.Features.Content.DocumentsViewModel? Stream { get; }
    public bool HasStream { get; }
    public LocalProfileViewModel Profile { get; }
    public AppearanceViewModel Appearance { get; }
    public string Greeting => Profile.IsReady ? Aquavelle.UI.Localization.AppText.Get("ui.hello") + Profile.SavedDisplayName : Aquavelle.UI.Localization.AppText.Get("welcome");
    public IRelayCommand OpenProfileCommand { get; }
    public IRelayCommand OpenAppearanceCommand { get; }
    public IRelayCommand OpenAssistantCommand { get; }
    public IRelayCommand OpenGuideCommand { get; }
    public IRelayCommand OpenAtlasCommand { get; }
    public IRelayCommand OpenBloomCommand { get; }
    public IRelayCommand OpenHavenCommand { get; }
    public IRelayCommand OpenGroveCommand { get; }
    public HomeViewModel(MainViewModel shell, LocalProfileViewModel profile)
    {
        // The actual original Main owns this same get-only workspace association, including local-only absence.
        var stream = shell.Workspace?.Stream;
        Stream = stream; HasStream = stream is not null;
        Profile = profile;
        Appearance = shell.Appearance;
        OpenProfileCommand = new RelayCommand(() => shell.Navigate("profile"));
        OpenAppearanceCommand = new RelayCommand(() => shell.Navigate("appearance"));
        OpenAssistantCommand = shell.OpenAssistantCommand;
        OpenGuideCommand = new RelayCommand(() => { if (!shell.Navigate("atlas")) shell.OpenAssistantCommand.Execute(null); });
        OpenAtlasCommand = new RelayCommand(() => { if (!shell.Navigate("atlas")) shell.Navigate("profile"); });
        OpenBloomCommand = new RelayCommand(() => { if (!shell.Navigate("bloom")) shell.Navigate("home"); });
        OpenHavenCommand = new RelayCommand(() => { if (!shell.Navigate("haven")) shell.Navigate("home"); });
        OpenGroveCommand = new RelayCommand(() => { if (!shell.Navigate("community")) shell.Navigate("home"); });
        profile.PropertyChanged += OnProfileChanged;
    }
    private void OnProfileChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(Profile.IsReady) or nameof(Profile.SavedDisplayName)) OnPropertyChanged(nameof(Greeting));
    }
    public void Dispose() => Profile.PropertyChanged -= OnProfileChanged;
}
