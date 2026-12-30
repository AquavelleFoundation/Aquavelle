// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.AI.Abstractions;
using Innvt.Framework.Core.Archives;
using Innvt.Framework.Modules.Chat;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class R885_SharedFeatureAdoptionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-r885-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [AvaloniaFact]
    public async Task R885_And_R1204_AquavelleConsumesSharedFrameworkCapabilitiesAndKeepsHavenNameLabelAndPlaceholdersDistinct()
    {
        // 1. Product domain & application layers preserve strict boundary free of Platform.Contracts.
        var appRefs = typeof(LocalStorageIdentity).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        Assert.DoesNotContain("Aquavelle.Platform.Contracts", appRefs, StringComparer.Ordinal);
        Assert.Contains("Innvt.Framework.Abstractions", appRefs, StringComparer.Ordinal);

        // 2. Shared Framework UI/AI/Archive primitives remain directly consumed.
        Assert.True(typeof(GlassSurface).IsSubclassOf(typeof(Innvt.Framework.Avalonia.Controls.GlassSurface)));
        Assert.Equal("c8db4ff9e15dd42f8b576161d801a9a92fec914d309c9b1869b12ed8aa50a506", BrandMarkGeometry.SourceSha256);
        Assert.NotNull(typeof(ChatView));
        Assert.NotNull(typeof(PasswordContainerOperation));
        Assert.NotNull(typeof(IUnifiedAiClient));

        // 3. Shared feature register documents all core cross-product capabilities.
        var repoRoot = FindRepoRoot();
        var register = File.ReadAllText(Path.Combine(repoRoot, "docs/platform/SHARED_FEATURE_REGISTER.md"));
        Assert.Contains("Innvt.Framework.Modules.Chat", register);
        Assert.Contains("Innvt.Framework.Modules.Calendar", register);
        Assert.Contains("Innvt.Framework.AI.Ava", register);
        Assert.Contains("Aquavelle", register);
        Assert.Contains("Tapal", register);
        Assert.Contains("Kanakkupilla", register);

        // 4. R1204 native label hardening: both Market and Haven show the visible Name/Title label while keeping PlaceholderText distinct.
        Directory.CreateDirectory(_directory);
        var locale = new AppLocaleService(Path.Combine(_directory, "lang.json"));
        var session = new CloudSessionViewModel(new NoopAuth(), Path.Combine(_directory, "gw.json"));
        var files = new NoopFiles();
        var workspace = new PlatformWorkspace(locale, session, new NoopLocal(), files, files, files, new NoopPlayback(),
            new ConnectedDraftStore(new NoopSecure(), Path.Combine(_directory, "drafts")));
        var init = new ReadyInit();
        var profile = new LocalProfileViewModel(new NoopAppInfo(), init, new NoopProfiles(), new NoopAccessibility(),
            NullLogger<LocalProfileViewModel>.Instance);
        var main = new MainViewModel(profile, new AppearanceViewModel(new NoopPreferences(), new ManualVisualEnvironment()), workspace);
        var window = new Window { Width = 960, Height = 820, Content = new MainView(main) };

        try
        {
            await main.InitializeAsync();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(main.Navigate("haven"));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var havenView = window.GetVisualDescendants().OfType<DiscoveryView>().Single();
            workspace.Haven.NewDraft();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var expectedNameLabel = AppText.Get("ui.name.or.title");
            var labelBlock = havenView.GetLogicalDescendants().OfType<TextBlock>()
                .FirstOrDefault(tb => string.Equals(tb.Text, expectedNameLabel, StringComparison.Ordinal));
            Assert.NotNull(labelBlock);
            Assert.True(labelBlock!.IsVisible);

            var nameBox = havenView.GetLogicalDescendants().OfType<TextBox>()
                .FirstOrDefault(box => string.Equals(box.PlaceholderText, expectedNameLabel, StringComparison.Ordinal));
            Assert.NotNull(nameBox);
            Assert.True(string.IsNullOrEmpty(nameBox!.Text));
        }
        finally
        {
            window.Close();
            main.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task R1204_And_R103_DiscoveryLabeledTextFieldsAndSpatialShellKeyboardReflowAdoptFrameworkWave24()
    {
        Directory.CreateDirectory(_directory);
        var locale = new AppLocaleService(Path.Combine(_directory, "lang-w24.json"));
        var session = new CloudSessionViewModel(new NoopAuth(), Path.Combine(_directory, "gw-w24.json"));
        var files = new NoopFiles();
        var workspace = new PlatformWorkspace(locale, session, new NoopLocal(), files, files, files, new NoopPlayback(),
            new ConnectedDraftStore(new NoopSecure(), Path.Combine(_directory, "drafts-w24")));
        var init = new ReadyInit();
        var profile = new LocalProfileViewModel(new NoopAppInfo(), init, new NoopProfiles(), new NoopAccessibility(),
            NullLogger<LocalProfileViewModel>.Instance);
        var main = new MainViewModel(profile, new AppearanceViewModel(new NoopPreferences(), new ManualVisualEnvironment()), workspace);
        var window = new Window { Width = 960, Height = 820, Content = new MainView(main) };

        try
        {
            await main.InitializeAsync();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            if (main.ShowWelcome)
            {
                var welcome = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "EnterStreamAction");
                new ButtonAutomationPeer(welcome).Invoke();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            Assert.True(main.Navigate("market"));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var marketView = window.GetVisualDescendants().OfType<DiscoveryView>().Single();
            workspace.Market.NewDraft();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            foreach (var fieldName in new[]
                     {
                         "DiscoveryBrowseRegionField",
                         "DiscoveryNameField",
                         "DiscoveryRegionField",
                         "DiscoveryProductField",
                         "DiscoveryPriceField",
                         "DiscoveryScientificField",
                         "DiscoveryRegulatoryField",
                         "DiscoveryTagsField",
                         "DiscoveryProofObservedField",
                         "DiscoveryProofExpiresField",
                     })
            {
                var field = marketView.GetLogicalDescendants().OfType<Innvt.Framework.Avalonia.Controls.LabeledTextField>()
                    .SingleOrDefault(f => string.Equals(f.Name, fieldName, StringComparison.Ordinal));
                Assert.NotNull(field);
            }

            var nameField = marketView.GetLogicalDescendants().OfType<Innvt.Framework.Avalonia.Controls.LabeledTextField>()
                .Single(f => string.Equals(f.Name, "DiscoveryNameField", StringComparison.Ordinal));
            var labelPart = nameField.GetLogicalDescendants().OfType<TextBlock>().Single(tb => tb.Name == "PART_Label");
            var inputPart = nameField.GetLogicalDescendants().OfType<TextBox>().Single(tb => tb.Name == "PART_InputBox");
            Assert.Equal(AppText.Get("ui.name.or.title"), labelPart.Text);
            Assert.True(labelPart.IsVisible);
            Assert.Same(labelPart, AutomationProperties.GetLabeledBy(inputPart));

            // Verbatim zero/empty semantics: PlaceholderText is never substituted into Text.
            nameField.Text = "0";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("0", workspace.Market.Name);
            Assert.Equal("0", inputPart.Text);

            nameField.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, workspace.Market.Name);
            Assert.Equal(AppText.Get("ui.name.or.title"), inputPart.PlaceholderText);

            // R103: InnvtSpatialShell owns single-source InputPane reflow & KeyboardInsetBottom without double-padding inner WorkspaceShell.
            var spatialShell = window.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.InnvtSpatialShell>().Single();
            Assert.True(spatialShell.IsVisible);
            Assert.True(spatialShell.AdjustForInputPane);
            Assert.True(inputPart.Focus(NavigationMethod.Tab));
            Dispatcher.UIThread.RunJobs();

            spatialShell.ApplyInputPaneStateForTesting(InputPaneState.Open, new Rect(0, 500, 960, 320));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(320d, spatialShell.KeyboardInsetBottom);
            Assert.Same(inputPart, window.FocusManager?.GetFocusedElement());

            var innerShell = window.GetVisualDescendants().OfType<WorkspaceShell>().Single();
            var innerLayoutRoot = innerShell.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "LayoutRoot");
            Assert.Equal(0d, innerLayoutRoot.Margin.Bottom);

            var innerAdaptiveShell = innerShell.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.AdaptiveShell>().Single();
            Assert.False(innerAdaptiveShell.AdjustForInputPane);
            innerAdaptiveShell.ApplyInputPaneStateForTesting(InputPaneState.Open, new Rect(0, 500, 960, 320));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(0d, innerAdaptiveShell.KeyboardInsetBottom);

            spatialShell.ApplyInputPaneStateForTesting(InputPaneState.Closed, default);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(0d, spatialShell.KeyboardInsetBottom);
        }
        finally
        {
            window.Close();
            main.Dispose();
        }
    }

    private static string FindRepoRoot([CallerFilePath] string? callerFilePath = null)
    {
        foreach (var seed in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory(), callerFilePath })
        {
            if (string.IsNullOrWhiteSpace(seed))
                continue;
            var dir = File.Exists(seed) ? new FileInfo(seed).Directory : new DirectoryInfo(seed);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "docs/platform/SHARED_FEATURE_REGISTER.md")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        throw new DirectoryNotFoundException("Could not locate Aquavelle/Repositories root.");
    }

    private sealed class ReadyInit : IDatabaseInitializationService
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAuth : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopLocal : ILocalWorkspaceService
    {
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([]);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([]);
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopFiles : ILocalAttachmentFiles, IWorkspaceArchiveFiles, IWorkspaceArchiveService
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => Task.FromResult<ChosenAttachment?>(null);
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => Task.FromResult(new LocalAttachmentExportResult(false));
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) => Task.FromResult(new WorkspaceArchiveExportResult(false));
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => Task.FromResult<Stream?>(null);
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => Task.CompletedTask;
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoopSecure : ISecureStorageService
    {
        public Task<string?> GetAsync(string key) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value) => Task.CompletedTask;
        public Task<bool> RemoveAsync(string key) => Task.FromResult(true);
    }

    private sealed class NoopPlayback : IMediaPlayback
    {
        public MediaPlaybackAvailability Availability => new(false, "Unused");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoopAppInfo : IAppInfoService { public AppStatusDto GetStatus() => new("Aquavelle", "0.2.0", "/tmp/r885.db"); }
    private sealed class NoopAccessibility : IAccessibilityService { public double FontScale => 1.0; public event EventHandler? FontScaleChanged { add { } remove { } } }
    private sealed class NoopPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class NoopProfiles : ILocalProfileService
    {
        private readonly AppProfileDto _p = new(Guid.NewGuid(), "Local user", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_p);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) => Task.FromResult(_p);
    }
}
