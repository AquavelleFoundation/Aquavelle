// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Nodes;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Synthetic.Desktop;
using Aquavelle.UI.Features.Connected;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Avalonia.Desktop;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class MacShutdownAndBrandNameTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "Aquavelle-shutdown-brand-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_directory))
            return;
        try { Directory.Delete(_directory, recursive: true); }
        catch { }
    }

    [Fact]
    public async Task WriteForShutdownAsync_WithWarmCachePersistsEncryptedDraftWithoutTouchingSecureStorage()
    {
        var ct = TestContext.Current.CancellationToken;
        var secure = new CountingSecureStorage();
        var store = new ConnectedDraftStore(secure, _directory);
        var gateway = "https://one.example/";
        var account = Guid.NewGuid();
        var profile = Guid.NewGuid();

        await store.WriteAsync(gateway, account, profile, "bloom", new JsonObject { ["body"] = "initial" }, ct);
        Assert.True(secure.TotalCalls > 0);

        secure.ResetCounts();
        await store.WriteForShutdownAsync(gateway, account, profile, "bloom", new JsonObject { ["body"] = "saved-on-quit" }, ct);
        Assert.Equal(0, secure.GetCalls);
        Assert.Equal(0, secure.SetCalls);
        Assert.Equal(0, secure.RemoveCalls);

        var reader = new ConnectedDraftStore(secure, _directory);
        var loaded = await reader.ReadAsync(gateway, account, profile, "bloom", ct);
        Assert.NotNull(loaded);
        Assert.Equal("saved-on-quit", loaded!["body"]!.GetValue<string>());
    }

    [Fact]
    public async Task WriteForShutdownAsync_OnColdStoreSkipsSecureStorageCleanlyWithZeroCalls()
    {
        var ct = TestContext.Current.CancellationToken;
        var failingStorage = new ThrowingOnAccessSecureStorage();
        var store = new ConnectedDraftStore(failingStorage, _directory);

        await store.WriteForShutdownAsync(
            "https://one.example/",
            Guid.NewGuid(),
            Guid.NewGuid(),
            "grove",
            new JsonObject { ["body"] = "cold-unsaved" },
            ct);

        Assert.Equal(0, failingStorage.Calls);
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void ApplicationClasses_ExposeExplicitBrandNamesNeverAvaloniaDefault()
    {
        var productionApp = new App();
        Assert.Equal("Aquavelle", productionApp.Name);
        Assert.NotEqual("Avalonia Application", productionApp.Name);
        Assert.Equal(App.DefaultIdentity, InnvtApplicationConfigurator.GetIdentity(productionApp));
        Assert.True(InnvtApplicationConfigurator.TryGetConfiguredDisplayName(productionApp, out var resolvedAppName));
        Assert.Equal("Aquavelle", resolvedAppName);
        InnvtApplicationConfigurator.VerifyConfigured(productionApp);
        Assert.NotNull(InnvtDesktopBootstrap.Build<App>(App.DefaultIdentity));

        var syntheticApp = new SyntheticApplication();
        Assert.Equal("Aquavelle Synthetic Preview", syntheticApp.Name);
        Assert.NotEqual("Avalonia Application", syntheticApp.Name);
        Assert.Equal(SyntheticApplication.DefaultIdentity, InnvtApplicationConfigurator.GetIdentity(syntheticApp));
        Assert.True(InnvtApplicationConfigurator.TryGetConfiguredDisplayName(syntheticApp, out var resolvedSyntheticName));
        Assert.Equal("Aquavelle Synthetic Preview", resolvedSyntheticName);
        InnvtApplicationConfigurator.VerifyConfigured(syntheticApp);
        Assert.NotNull(InnvtDesktopBootstrap.Build<SyntheticApplication>(SyntheticApplication.DefaultIdentity));
    }

    [AvaloniaFact]
    public void DesktopVisualEnvironment_DeduplicatesUnchangedSourceNotificationsAndPublishesRealChanges()
    {
        using var source = new MutablePreferencesSource(new(ReducedMotion: false, ReducedTransparency: false, HighContrast: false));
        using var environment = new DesktopVisualEnvironment(source);
        var notifications = 0;
        environment.Changed += (_, _) => notifications++;

        Assert.False(environment.RefreshIfChanged());
        Assert.False(environment.SetActiveIfChanged(true));
        source.PushWithoutChanging();
        Assert.Equal(0, notifications);

        source.SetSnapshot(new(ReducedMotion: true, ReducedTransparency: true, HighContrast: false));
        Assert.True(notifications > 0);
        Assert.True(environment.Snapshot.ReduceMotion);
        Assert.True(environment.Snapshot.ReduceTransparency);

        notifications = 0;
        Assert.False(environment.RefreshIfChanged());
        source.PushWithoutChanging();
        Assert.Equal(0, notifications);
    }

    private sealed class MutablePreferencesSource(SystemPresentationPreferencesSnapshot initial)
        : ISystemPresentationPreferencesSource
    {
        private SystemPresentationPreferencesSnapshot _snapshot = initial;

        public SystemPresentationPreferencesSnapshot Snapshot => _snapshot;
        public event EventHandler? Changed;

        public void SetSnapshot(SystemPresentationPreferencesSnapshot next, bool notify = true)
        {
            _snapshot = next;
            if (notify) Changed?.Invoke(this, EventArgs.Empty);
        }

        public void PushWithoutChanging() => Changed?.Invoke(this, EventArgs.Empty);
        public void Refresh() { }
        public void Dispose() { }
    }

    private sealed class CountingSecureStorage : ISecureStorageService
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        internal int GetCalls { get; private set; }
        internal int SetCalls { get; private set; }
        internal int RemoveCalls { get; private set; }
        internal int TotalCalls => GetCalls + SetCalls + RemoveCalls;

        internal void ResetCounts()
        {
            GetCalls = 0;
            SetCalls = 0;
            RemoveCalls = 0;
        }

        public Task<string?> GetAsync(string key)
        {
            GetCalls++;
            return Task.FromResult(_values.TryGetValue(key, out var value) ? value : null);
        }

        public Task SetAsync(string key, string value)
        {
            SetCalls++;
            _values[key] = value;
            return Task.CompletedTask;
        }

        public Task<bool> RemoveAsync(string key)
        {
            RemoveCalls++;
            return Task.FromResult(_values.Remove(key));
        }
    }

    private sealed class ThrowingOnAccessSecureStorage : ISecureStorageService
    {
        internal int Calls { get; private set; }

        public Task<string?> GetAsync(string key)
        {
            Calls++;
            throw new InvalidOperationException("Cold shutdown preservation must never read secure storage.");
        }

        public Task SetAsync(string key, string value)
        {
            Calls++;
            throw new InvalidOperationException("Cold shutdown preservation must never write secure storage.");
        }

        public Task<bool> RemoveAsync(string key)
        {
            Calls++;
            throw new InvalidOperationException("Cold shutdown preservation must never remove secure storage.");
        }
    }
}
