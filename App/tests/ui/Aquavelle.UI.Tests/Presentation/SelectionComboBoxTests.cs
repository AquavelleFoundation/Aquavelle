// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Profile;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class SelectionComboBoxTests
{
    [AvaloniaFact]
    public void ReadOnlyProviderIgnoresValueWritesWithoutChangingSelectionOrDisabledState()
    {
        var choices = new SelectionComboBox { ItemsSource = new[] { "System", "Light", "Dark" }, SelectedIndex = 0 };
        AutomationProperties.SetName(choices, "Appearance");
        var window = Show(choices);
        try
        {
            var peer = ControlAutomationPeer.CreatePeerForElement(choices)!;
            var value = Provider<IValueProvider>(peer);
            Assert.NotSame(peer, value); // The native/public provider lookup receives the decorator.
            Assert.True(value.IsReadOnly);
            Assert.Equal("System", value.Value);
            Assert.Equal("Appearance", peer.GetName());
            Assert.Equal(AutomationControlType.ComboBox, peer.GetAutomationControlType());
            Assert.Equal(typeof(ComboBox), choices.StyleKey);
            Assert.Contains(choices.GetVisualDescendants().OfType<ContentPresenter>(),
                presenter => presenter.Name == "PART_ContentPresenter");

            var changes = 0;
            choices.PropertyChanged += (_, args) =>
            {
                if (args.Property == ComboBox.SelectedItemProperty) changes++;
            };
            string?[] requests = [null, "Light", string.Empty, "unknown", "  Dark  ", "\0", new string('x', 512)];
            foreach (var request in requests) value.SetValue(request);
            choices.IsEnabled = false;
            foreach (var request in requests) value.SetValue(request);
            Settle(window);

            Assert.False(peer.IsEnabled());
            Assert.True(value.IsReadOnly);
            Assert.Equal("System", value.Value);
            Assert.Equal("System", choices.SelectedItem);
            Assert.Equal(0, changes);
            Assert.False(choices.IsDropDownOpen);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void OriginalSelectionAndExpansionProvidersKeepRealizedAndCollapsedValueLabels()
    {
        var choices = new SelectionComboBox { ItemsSource = new[] { "System", "Light", "Dark" }, SelectedIndex = 0 };
        var window = Show(choices);
        try
        {
            var peer = ControlAutomationPeer.CreatePeerForElement(choices)!;
            var value = Provider<IValueProvider>(peer);
            var selection = Provider<ISelectionProvider>(peer);
            var expansion = Provider<IExpandCollapseProvider>(peer);
            Assert.Same(peer, selection);
            Assert.Same(peer, expansion);
            Assert.Equal("System", Assert.Single(selection.GetSelection()).GetName());
            Assert.False(selection.CanSelectMultiple);

            expansion.Expand();
            Settle(window);
            Assert.True(choices.IsDropDownOpen);
            Assert.Equal(ExpandCollapseState.Expanded, expansion.ExpandCollapseState);
            var light = Assert.IsType<ComboBoxItem>(choices.ContainerFromIndex(1));
            var lightPeer = ControlAutomationPeer.CreatePeerForElement(light)!;
            Provider<ISelectionItemProvider>(lightPeer).Select();
            Settle(window);
            Assert.Equal("Light", choices.SelectedItem);
            Assert.Equal("Light", value.Value);

            expansion.Collapse();
            Settle(window);
            Assert.False(choices.IsDropDownOpen);
            Assert.Equal(ExpandCollapseState.Collapsed, expansion.ExpandCollapseState);
            Assert.Equal("Light", Assert.Single(selection.GetSelection()).GetName());
            Assert.Equal("Light", value.Value); // Original peer supplies the collapsed unrealized label.
            value.SetValue("Dark");
            Assert.Equal("Light", choices.SelectedItem);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CompiledSelectorsKeepBindingsAndExplicitProfileSaveWhileValueRequestsStayReadOnly()
    {
        var preferences = new Preferences();
        var profiles = new Profiles();
        using var appearance = new AppearanceViewModel(preferences, new ManualVisualEnvironment());
        using var profile = new LocalProfileViewModel(new AppInfo(), new Initialization(), profiles, new Accessibility(),
            NullLogger<LocalProfileViewModel>.Instance);
        var originalTheme = Avalonia.Application.Current!.RequestedThemeVariant;
        Window? window = null;
        try
        {
            await appearance.InitializeAsync();
            await profile.InitializeCommand.ExecuteAsync(null);
            var content = new StackPanel
            {
                Children = { new AppearanceView { DataContext = appearance }, new ProfileView { DataContext = profile } }
            };
            window = Show(content);
            var selectors = content.GetVisualDescendants().OfType<SelectionComboBox>()
                .ToDictionary(control => AutomationProperties.GetName(control)!);
            Assert.Equal(3, selectors.Count);
            var appearanceChoice = selectors["Appearance"];
            var materialChoice = selectors[Aquavelle.Presentation.Localization.PresentationText.Get("shared.material.label")];
            var currencyChoice = selectors["Preferred currency"];

            foreach (var control in selectors.Values)
            {
                var value = Provider<IValueProvider>(ControlAutomationPeer.CreatePeerForElement(control)!);
                Assert.True(value.IsReadOnly);
                Assert.Equal(typeof(ComboBox), control.StyleKey);
                value.SetValue(null);
                value.SetValue("unsupported");
            }
            Provider<IValueProvider>(ControlAutomationPeer.CreatePeerForElement(appearanceChoice)!).SetValue("Dark");
            Provider<IValueProvider>(ControlAutomationPeer.CreatePeerForElement(materialChoice)!).SetValue("Solid");
            Provider<IValueProvider>(ControlAutomationPeer.CreatePeerForElement(currencyChoice)!).SetValue("EUR");
            Settle(window);
            Assert.Equal(AppearanceMode.System, appearance.Appearance);
            Assert.Equal(MaterialMode.Glass, appearance.Material);
            Assert.Equal(Currency.INR, profile.PreferredCurrency);
            Assert.Empty(preferences.Saved);
            Assert.Equal(0, profiles.Saves);

            appearanceChoice.SelectedItem = AppearanceMode.Light;
            materialChoice.SelectedItem = MaterialMode.Solid;
            currencyChoice.SelectedItem = Currency.EUR;
            Settle(window);
            Assert.Equal(AppearanceMode.Light, appearance.Appearance);
            Assert.Equal(MaterialMode.Solid, appearance.Material);
            Assert.Equal(Currency.EUR, profile.PreferredCurrency);
            Assert.Equal(new PresentationPreferences(AppearanceMode.Light, MaterialMode.Solid), preferences.Saved.Last());
            Assert.True(profile.IsDirty);
            Assert.Equal(0, profiles.Saves);
            await profile.SaveCommand.ExecuteAsync(null);
            Assert.Equal(1, profiles.Saves);
            Assert.False(profile.IsDirty);
        }
        finally
        {
            window?.Close();
            Avalonia.Application.Current!.RequestedThemeVariant = originalTheme;
        }
    }

    private static T Provider<T>(AutomationPeer peer) where T : class => Assert.IsAssignableFrom<T>(peer.GetProvider<T>());
    private static Window Show(Control content)
    {
        var window = new Window { Content = content, Width = 800, Height = 800 };
        window.Show();
        Settle(window);
        return window;
    }
    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class Preferences : IPresentationPreferenceStore
    {
        public List<PresentationPreferences> Saved { get; } = [];
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default)
        { Saved.Add(preferences); return Task.CompletedTask; }
    }
    private sealed class AppInfo : IAppInfoService
    {
        public AppStatusDto GetStatus() => new("Aquavelle", "0.1.0", "/temporary/aquavelle.db");
    }
    private sealed class Initialization : IDatabaseInitializationService
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class Accessibility : IAccessibilityService
    {
        public double FontScale => 1;
        public event EventHandler? FontScaleChanged { add { } remove { } }
    }
    private sealed class Profiles : ILocalProfileService
    {
        private AppProfileDto _profile = new(Guid.NewGuid(), "Local user", Currency.INR, DateTime.UtcNow);
        public int Saves { get; private set; }
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_profile);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default)
        {
            Saves++;
            _profile = _profile with { DisplayName = displayName, PreferredCurrency = preferredCurrency };
            return Task.FromResult(_profile);
        }
    }
}
