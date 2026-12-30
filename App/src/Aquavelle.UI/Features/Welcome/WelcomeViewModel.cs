// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Globalization;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Design;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
namespace Aquavelle.UI.Features.Welcome;
public sealed partial class WelcomeViewModel : ObservableObject, IDisposable
{
    private static readonly string[] Scenes = ["water-garden", "wetland", "forest-stream", "urban-garden", "mangrove", "marine"];
    private readonly Action? _enterStream;
    private readonly Action<bool>? _onVendorModeChanged;
    private Bitmap? _sceneBitmap;
    public double ArtHeight => 320 / Math.Max(1, Profile.BodyFontSize / DesignMetrics.FontBody);
    public string SceneUri { get; } = "avares://Aquavelle.UI/Assets/welcome/" + Scenes[Random.Shared.Next(Scenes.Length)] + ".png";
    public Bitmap? SceneBitmap => _sceneBitmap;
    public LocalProfileViewModel Profile { get; }
    public AppearanceViewModel Appearance { get; }
    public AppLocaleService Locale { get; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMemberMode))]
    private bool _isVendorMode;
    public bool IsMemberMode => !IsVendorMode;
    public string SelectedLanguageLabel => "All World Languages · " + ResolveLanguageDisplayName(Locale.Preferences.UiLanguage);
    public bool CanEnterStream => !Profile.HasError && !Profile.IsInitializing;
    public string EnterStreamLabel => Profile.IsInitializing ? "Preparing your nature space…" : "Enter Stream";
    public IRelayCommand SelectMemberModeCommand { get; }
    public IRelayCommand SelectVendorModeCommand { get; }
    public IRelayCommand EnterStreamCommand { get; }
    public WelcomeViewModel(LocalProfileViewModel profile, AppearanceViewModel appearance, AppLocaleService locale,
        Action? enterStream = null, Action<bool>? onVendorModeChanged = null)
    {
        Profile = profile;
        Appearance = appearance;
        Locale = locale;
        _enterStream = enterStream;
        _onVendorModeChanged = onVendorModeChanged;
        _sceneBitmap = LoadSceneBitmap(SceneUri);
        SelectMemberModeCommand = new RelayCommand(() => IsVendorMode = false);
        SelectVendorModeCommand = new RelayCommand(() => IsVendorMode = true);
        EnterStreamCommand = new RelayCommand(() => { if (CanEnterStream) _enterStream?.Invoke(); }, () => CanEnterStream);
        profile.PropertyChanged += ProfileChanged;
        locale.Changed += LocaleChanged;
    }
    partial void OnIsVendorModeChanged(bool value) => _onVendorModeChanged?.Invoke(value);
    private void LocaleChanged(object? sender, EventArgs args) => OnPropertyChanged(nameof(SelectedLanguageLabel));
    private static string ResolveLanguageDisplayName(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return "English";
        var trimmed = tag.Trim();
        if (trimmed.Equals("en", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
            return "English";
        try { return CultureInfo.GetCultureInfo(trimmed).EnglishName; }
        catch (CultureNotFoundException) { return trimmed; }
    }
    private void ProfileChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(Profile.BodyFontSize)) OnPropertyChanged(nameof(ArtHeight));
        if (args.PropertyName is nameof(Profile.IsInitializing) or nameof(Profile.HasError) or nameof(Profile.IsReady))
        {
            OnPropertyChanged(nameof(CanEnterStream));
            OnPropertyChanged(nameof(EnterStreamLabel));
            EnterStreamCommand.NotifyCanExecuteChanged();
        }
    }
    public void Dispose()
    {
        Profile.PropertyChanged -= ProfileChanged;
        Locale.Changed -= LocaleChanged;
        var bitmap = _sceneBitmap;
        _sceneBitmap = null;
        bitmap?.Dispose();
    }
    private static Bitmap? LoadSceneBitmap(string avaresUri)
    {
        try
        {
            var uri = new Uri(avaresUri);
            if (!AssetLoader.Exists(uri)) return null;
            using var stream = AssetLoader.Open(uri);
            return new Bitmap(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
