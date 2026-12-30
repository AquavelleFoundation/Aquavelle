// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Tests.Features.Workspace;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Archives;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Design;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Features.Projects;

public sealed class ConnectedProtectedProjectExportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-r1230-export-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task ArchiveInterfaceDefaultRefusesProtectedExportWithoutTouchingDestinationAndForwardsLocalBackup()
    {
        IWorkspaceArchiveFiles legacyOnly = new LegacyOnlyArchiveFiles();
        using var localStream = new MemoryStream([1, 2, 3], writable: false);
        Assert.True((await legacyOnly.SaveExportAsync(localStream, WorkspaceExportKind.LocalBackup, TestContext.Current.CancellationToken)).Saved);
        Assert.Equal(1, ((LegacyOnlyArchiveFiles)legacyOnly).LegacySaves);

        using var unreadStream = new TrackingStream([10, 20, 30]);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            legacyOnly.SaveExportAsync(unreadStream, WorkspaceExportKind.ProtectedConnectedProject, TestContext.Current.CancellationToken));
        Assert.Equal(0, unreadStream.Reads);
        Assert.Equal(1, ((LegacyOnlyArchiveFiles)legacyOnly).LegacySaves);
    }

    [Fact]
    public async Task WorkspaceArchiveFilesUsesDistinctProjectPickerOptionsAndCommitsAtomically()
    {
        Directory.CreateDirectory(_directory);
        var destination = Path.Combine(_directory, "existing.aquavelle-project");
        File.WriteAllBytes(destination, [9, 8, 7]);
        var selectedFile = new FakeStorageFile(new Uri(destination));
        var picker = new FakeStorageProvider(selectedFile.AsStorageFile());
        var files = new WorkspaceArchiveFiles(() => picker.AsStorageProvider());

        var payload = new byte[] { 1, 2, 3, 4, 5, 6 };
        using var source = new TrackingStream(payload)
        {
            AfterFirstRead = () => Assert.Equal([9, 8, 7], File.ReadAllBytes(destination))
        };

        var result = await files.SaveExportAsync(source, WorkspaceExportKind.ProtectedConnectedProject, TestContext.Current.CancellationToken);
        Assert.True(result.Saved);
        Assert.Null(result.CleanupFailure);
        Assert.Equal(payload, File.ReadAllBytes(destination));
        Assert.Equal(new[] { destination }, Directory.GetFiles(_directory));
        Assert.Equal(0, selectedFile.WriteOpens);
        Assert.Equal(1, selectedFile.Disposals);

        Assert.NotNull(picker.LastSaveOptions);
        Assert.Equal(AppText.Get("ui.project.export.save.picker.title"), picker.LastSaveOptions!.Title);
        Assert.Equal("Aquavelle-project.aquavelle-project", picker.LastSaveOptions.SuggestedFileName);
        Assert.Equal("aquavelle-project", picker.LastSaveOptions.DefaultExtension);
        var filter = Assert.Single(picker.LastSaveOptions.FileTypeChoices!);
        Assert.Equal(AppText.Get("ui.project.export.file.type"), filter.Name);
        Assert.Equal(new[] { "*.aquavelle-project" }, filter.Patterns);
    }

    [Theory]
    [InlineData("content://documents/project.aquavelle-project")]
    [InlineData("https://cloud.example/project.aquavelle-project")]
    public async Task WorkspaceArchiveFilesRefusesUnsupportedProviderForProtectedProjectBeforeReading(string uri)
    {
        var selectedFile = new FakeStorageFile(new Uri(uri));
        var files = new WorkspaceArchiveFiles(() => new FakeStorageProvider(selectedFile.AsStorageFile()).AsStorageProvider());
        using var source = new TrackingStream([1, 2, 3]);

        var error = await Assert.ThrowsAsync<NotSupportedException>(() =>
            files.SaveExportAsync(source, WorkspaceExportKind.ProtectedConnectedProject, TestContext.Current.CancellationToken));
        Assert.Equal(AppText.Get("ui.project.export.requires.local.atomic.destination"), error.Message);
        Assert.Equal(0, source.Reads);
        Assert.Equal(0, selectedFile.WriteOpens);
        Assert.Equal(1, selectedFile.Disposals);
    }

    [AvaloniaTheory]
    [InlineData("  exact whitespace & বাংলা password  ")]
    [InlineData(" ")]
    public async Task ValidProtectedExportWritesOpaqueV1FileThatRoundtripsAndPreservesDraftsAndAqvback1(string password)
    {
        Directory.CreateDirectory(_directory);
        var destination = Path.Combine(_directory, "saved.aquavelle-project");
        var storageFile = new FakeStorageFile(new Uri(destination));
        var archiveFiles = new WorkspaceArchiveFiles(() => new FakeStorageProvider(storageFile.AsStorageFile()).AsStorageProvider());
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        var project = SampleProject(session);
        var preview = SamplePreview(project);
        var snapshot = SampleSnapshot(project, session.Account!.AccountId);
        ConfigureExportGateway(gateway, project, preview, snapshot);

        using var recoveryArchives = new UnusedRecoveryArchives();
        using var workspace = new PlatformWorkspace(
            new AppLocaleService(Path.Combine(_directory, "lang.json")),
            session,
            new UnusedLocalWorkspace(),
            recoveryArchives,
            archiveFiles,
            new NoAttachments(),
            new NoPlayback(),
            new ConnectedDraftStore(new InMemorySecureStorage(), Path.Combine(_directory, "drafts")));

        workspace.Recovery.Password = "untouched aqvback1 recovery password";
        workspace.Projects.Projects.Add(project);
        workspace.Projects.Selected = project;
        workspace.Projects.NewProject();
        workspace.Projects.Name = "Unchanged unsaved draft";
        workspace.Projects.Selected = project;
        workspace.Projects.ProtectedExportPassword = password;

        await workspace.Projects.ExportProtectedProjectCommand.ExecuteAsync(null);

        Assert.Equal(AppText.Get("ui.project.export.protected.saved"), workspace.Projects.Status);
        Assert.Empty(workspace.Projects.ProtectedExportPassword);
        Assert.False(workspace.Projects.IsBusy);
        Assert.Equal("Unchanged unsaved draft", workspace.Projects.Name);
        Assert.True(workspace.Projects.HasDraft);
        Assert.False(workspace.Projects.CaptureDraft().ContainsKey("protectedExportPassword"));
        if (!string.IsNullOrWhiteSpace(password))
            Assert.DoesNotContain(password.Trim(), workspace.Projects.CaptureDraft().ToJsonString());
        Assert.Equal("untouched aqvback1 recovery password", workspace.Recovery.Password);
        Assert.Equal(0, recoveryArchives.Calls);

        var fileBytes = File.ReadAllBytes(destination);
        Assert.StartsWith("INNVOPA1", Encoding.ASCII.GetString(fileBytes, 0, 8), StringComparison.Ordinal);

        var keeper = new OperationLocalExceptionKeeper();
        var op = new PasswordContainerOperation(PasswordContainerProfile.OpaqueV1, PasswordContainerFormat.DefaultMaximumPayloadBytes, keeper);
        var plaintext = op.Unprotect(fileBytes, Encoding.UTF8.GetBytes(password), TestContext.Current.CancellationToken);
        var inspected = ProjectSnapshotInspector.Inspect(plaintext);
        Assert.Equal(project.Id, inspected.ClaimedProjectId);
        Assert.Equal(project.Revision, inspected.ClaimedRevision);
        Assert.Equal(project.Tasks.Length, inspected.TaskCount);
        Assert.Equal(project.Observations.Length, inspected.ObservationCount);
        Assert.Equal(0, inspected.AttachmentMetadataCount);

        // R1228 scope review remains completely separate and read-only.
        await workspace.Projects.ReviewExportScopeCommand.ExecuteAsync(null);
        Assert.Contains(project.Id.ToString(), workspace.Projects.Status);
        Assert.Equal(1, storageFile.Disposals);
    }

    [AvaloniaTheory]
    [InlineData(4096, true)]
    [InlineData(4097, false)]
    public async Task PasswordByteLimitAllows4096Utf8BytesAndRefuses4097BytesBeforeNetworkOrArchive(int asciiCount, bool shouldSucceed)
    {
        var password = new string('a', asciiCount);
        await VerifyPasswordValidationBoundaryAsync(password, shouldSucceed,
            AppText.Get(shouldSucceed ? "ui.project.export.protected.saved" : "ui.project.export.password.too.long"));
    }

    [AvaloniaFact]
    public async Task MultiByteUtf8PasswordOver4096BytesAndUnpairedSurrogateAndEmptyRefuseBeforeIo()
    {
        await VerifyPasswordValidationBoundaryAsync("", false, AppText.Get("ui.project.export.password.required"));
        await VerifyPasswordValidationBoundaryAsync(null!, false, AppText.Get("ui.project.export.password.required"));
        await VerifyPasswordValidationBoundaryAsync(new string('界', 1366), false, AppText.Get("ui.project.export.password.too.long")); // 4098 UTF-8 bytes
        await VerifyPasswordValidationBoundaryAsync("prefix\uD800suffix", false, AppText.Get("ui.project.export.password.invalid"));
        await VerifyPasswordValidationBoundaryAsync(new string('é', 2048), true, AppText.Get("ui.project.export.protected.saved")); // 4096 UTF-8 bytes
    }

    private async Task VerifyPasswordValidationBoundaryAsync(string password, bool shouldSucceed, string expectedStatus)
    {
        Directory.CreateDirectory(_directory);
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        var project = SampleProject(session);
        var preview = SamplePreview(project);
        var snapshot = SampleSnapshot(project, session.Account!.AccountId);
        var networkCalls = 0;
        gateway.Route = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/export-scope", StringComparison.Ordinal))
            {
                networkCalls++;
                return Task.FromResult(Json(preview, PlatformJsonContext.Default.ProjectExportPreviewDto));
            }
            if (path.EndsWith("/export-snapshot", StringComparison.Ordinal))
            {
                networkCalls++;
                return Task.FromResult(Json(snapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto));
            }
            return null;
        };

        var destination = new CapturingArchiveFiles();
        using var vm = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, Guid.NewGuid() + ".json")), new NoAttachments(), destination);
        vm.Projects.Add(project);
        vm.Selected = project;
        vm.ProtectedExportPassword = password;

        await vm.ExportProtectedProjectCommand.ExecuteAsync(null);

        Assert.Equal(expectedStatus, vm.Status);
        Assert.False(vm.IsBusy);
        if (shouldSucceed)
        {
            Assert.Equal(2, networkCalls);
            Assert.Equal(1, destination.Saves);
            Assert.Empty(vm.ProtectedExportPassword);
            var unprotect = new PasswordContainerOperation(PasswordContainerProfile.OpaqueV1, PasswordContainerFormat.DefaultMaximumPayloadBytes, new OperationLocalExceptionKeeper());
            var plaintext = unprotect.Unprotect(destination.LastBytes!, Encoding.UTF8.GetBytes(password), TestContext.Current.CancellationToken);
            Assert.Equal(project.Id, ProjectSnapshotInspector.Inspect(plaintext).ClaimedProjectId);
        }
        else
        {
            Assert.Equal(0, networkCalls);
            Assert.Equal(0, destination.Saves);
            Assert.Equal(password, vm.ProtectedExportPassword);
        }
    }

    [AvaloniaFact]
    public async Task NullArchiveFilesAndUnsupportedDefaultInterfaceRefuseCleanlyWithoutClearingPassword()
    {
        Directory.CreateDirectory(_directory);
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        var project = SampleProject(session);
        var preview = SamplePreview(project);
        var snapshot = SampleSnapshot(project, session.Account!.AccountId);
        var networkCalls = 0;
        gateway.Route = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/export-scope", StringComparison.Ordinal)) { networkCalls++; return Task.FromResult(Json(preview, PlatformJsonContext.Default.ProjectExportPreviewDto)); }
            if (path.EndsWith("/export-snapshot", StringComparison.Ordinal)) { networkCalls++; return Task.FromResult(Json(snapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto)); }
            return null;
        };

        // 1. 3-arg constructor (null IWorkspaceArchiveFiles) refuses before network.
        using var noFilesVm = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "nofiles.json")), new NoAttachments());
        noFilesVm.Projects.Add(project);
        noFilesVm.Selected = project;
        noFilesVm.ProtectedExportPassword = "valid-password";
        await noFilesVm.ExportProtectedProjectCommand.ExecuteAsync(null);
        Assert.Equal(0, networkCalls);
        Assert.Equal(AppText.Get("ui.project.export.unavailable.on.device"), noFilesVm.Status);
        Assert.Equal("valid-password", noFilesVm.ProtectedExportPassword);

        // 2. Legacy-only IWorkspaceArchiveFiles throws NotSupportedException from default interface method before opening destination.
        var legacyOnly = new LegacyOnlyArchiveFiles();
        using var legacyVm = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "legacy.json")), new NoAttachments(), legacyOnly);
        legacyVm.Projects.Add(project);
        legacyVm.Selected = project;
        legacyVm.ProtectedExportPassword = "valid-password";
        await legacyVm.ExportProtectedProjectCommand.ExecuteAsync(null);
        Assert.Equal(2, networkCalls);
        Assert.Equal(0, legacyOnly.LegacySaves);
        Assert.IsType<NotSupportedException>(legacyVm.LastProtectedExport?.FirstFailure);
        Assert.Equal("valid-password", legacyVm.ProtectedExportPassword);
    }

    [AvaloniaFact]
    public async Task PickerCancelSaveUnknownAndCleanupWarningPreserveOrderAndHonestStatuses()
    {
        Directory.CreateDirectory(_directory);
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        var project = SampleProject(session);
        ConfigureExportGateway(gateway, project, SamplePreview(project), SampleSnapshot(project, session.Account!.AccountId));

        var destination = new CapturingArchiveFiles { SavedResult = false };
        using var vm = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "outcomes.json")), new NoAttachments(), destination);
        vm.Projects.Add(project);
        vm.Selected = project;
        vm.ProtectedExportPassword = "keep-on-cancel-and-failure";

        // 1. Cancelled picker preserves password and sets Cancelled status.
        await vm.ExportProtectedProjectCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.project.export.protected.cancelled"), vm.Status);
        Assert.Equal("keep-on-cancel-and-failure", vm.ProtectedExportPassword);
        Assert.Equal(CloudProjectsViewModel.ProtectedExportOutcome.Cancelled, vm.LastProtectedExport?.Outcome);

        // 2. Save failure reports Unknown status, retains parent failure in keeper, and keeps password.
        var saveFailure = new IOException("disk full");
        var disposeFailure = new IOException("handle leak");
        destination.ThrowOnSave = new AggregateException(saveFailure, disposeFailure);
        await vm.ExportProtectedProjectCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.project.export.protected.outcome.unknown"), vm.Status);
        Assert.Equal("keep-on-cancel-and-failure", vm.ProtectedExportPassword);
        Assert.Same(destination.ThrowOnSave, vm.LastProtectedExport?.Keeper.FirstFailure);
        Assert.Same(disposeFailure, Assert.Single(vm.LastProtectedExport!.CleanupFailures));
        Assert.Equal(CloudProjectsViewModel.ProtectedExportOutcome.Unknown, vm.LastProtectedExport.Outcome);

        // 3. Committed save + cleanup failure clears password, sets cleanup warning, preserves cleanup failure, and reports diagnostic failure.
        destination.ThrowOnSave = null;
        destination.SavedResult = true;
        var handleCleanup = new IOException("close warning");
        destination.CleanupFailure = handleCleanup;
        var diagnosticFailure = new InvalidOperationException("diagnostic sink threw");
        typeof(ConnectedFeatureViewModel).GetProperty("OperationDiagnostic", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(vm, (Action<Exception>)(_ => throw diagnosticFailure));

        await vm.ExportProtectedProjectCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.project.export.protected.saved.cleanup.warning"), vm.Status);
        Assert.Empty(vm.ProtectedExportPassword);
        Assert.Same(handleCleanup, vm.LastProtectedExport?.Keeper.FirstFailure);
        Assert.Equal(new Exception[] { handleCleanup, diagnosticFailure }, vm.LastProtectedExport!.CleanupFailures);
        var recordedCleanup = Assert.IsType<AggregateException>(vm.ProtectedExportCleanupFailure);
        Assert.Same(handleCleanup, recordedCleanup.InnerExceptions[0]);
        Assert.Same(diagnosticFailure, recordedCleanup.InnerExceptions[1]);
    }

    [AvaloniaFact]
    public async Task SaveFailureFollowedByStatusObserverFailurePreservesParentFailureFirst()
    {
        Directory.CreateDirectory(_directory);
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        var project = SampleProject(session);
        ConfigureExportGateway(gateway, project, SamplePreview(project), SampleSnapshot(project, session.Account!.AccountId));

        var saveError = new IOException("original save error");
        var observerError = new InvalidOperationException("status observer error");
        var destination = new CapturingArchiveFiles { ThrowOnSave = saveError };
        using var vm = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "order.json")), new NoAttachments(), destination);
        vm.Projects.Add(project);
        vm.Selected = project;
        vm.ProtectedExportPassword = "secret";
        vm.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.Status) && vm.LastProtectedExport is not null)
                throw observerError;
        };

        var thrown = await Assert.ThrowsAsync<AggregateException>(() => vm.ExportProtectedProjectCommand.ExecuteAsync(null));
        var ordered = FlattenInOrder(thrown).ToArray();
        Assert.Same(saveError, ordered[0]);
        Assert.Same(observerError, ordered[1]);
        Assert.Same(saveError, vm.LastProtectedExport?.Keeper.FirstFailure);
        Assert.Equal("secret", vm.ProtectedExportPassword);
    }

    [AvaloniaFact]
    public async Task PreviewAdvertisingProtectedDownloadRefusesBeforeSnapshotOrSave()
    {
        Directory.CreateDirectory(_directory);
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        var project = SampleProject(session);
        var preview = SamplePreview(project) with { ProtectedDownloadAvailable = true };
        var snapshotCalls = 0;
        gateway.Route = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/export-scope", StringComparison.Ordinal))
                return Task.FromResult(Json(preview, PlatformJsonContext.Default.ProjectExportPreviewDto));
            if (path.EndsWith("/export-snapshot", StringComparison.Ordinal))
            {
                snapshotCalls++;
                return Task.FromResult(Json(SampleSnapshot(project, session.Account!.AccountId), PlatformJsonContext.Default.ProjectExportSnapshotDto));
            }
            return null;
        };

        var destination = new CapturingArchiveFiles();
        using var vm = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "compat.json")), new NoAttachments(), destination);
        vm.Projects.Add(project);
        vm.Selected = project;
        vm.ProtectedExportPassword = "valid-password";

        await vm.ExportProtectedProjectCommand.ExecuteAsync(null);
        Assert.Equal(0, snapshotCalls);
        Assert.Equal(0, destination.Saves);
        Assert.Equal(AppText.Get("ui.project.export.scope.incompatible"), vm.Status);
        Assert.Equal("valid-password", vm.ProtectedExportPassword);
    }

    private static IEnumerable<Exception> FlattenInOrder(Exception error) => error is AggregateException aggregate
        ? aggregate.InnerExceptions.SelectMany(FlattenInOrder)
        : [error];

    [AvaloniaTheory]
    [InlineData("aba-selection")]
    [InlineData("aba-password")]
    [InlineData("actor-switch")]
    [InlineData("dispose")]
    public async Task AbaOrContextSwitchOrDisposeAbortsBeforeSaveAndClearsPrivatePasswordOnContextOrDispose(string mode)
    {
        Directory.CreateDirectory(_directory);
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        var project = SampleProject(session);
        var preview = SamplePreview(project);
        var snapshot = SampleSnapshot(project, session.Account!.AccountId);
        var enteredPreview = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePreview = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshotCalls = 0;

        gateway.Route = (request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/export-scope", StringComparison.Ordinal))
            {
                enteredPreview.TrySetResult();
                return WaitAsync(releasePreview.Task, ct);
            }
            if (path.EndsWith("/export-snapshot", StringComparison.Ordinal))
            {
                snapshotCalls++;
                return Task.FromResult(Json(snapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto));
            }
            return null;
        };

        var destination = new CapturingArchiveFiles();
        using var vm = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, mode + ".json")), new NoAttachments(), destination);
        vm.Projects.Add(project);
        vm.Selected = project;
        vm.ProtectedExportPassword = "transient-secret";

        var task = vm.ExportProtectedProjectCommand.ExecuteAsync(null);
        await enteredPreview.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        if (mode == "aba-selection")
        {
            vm.Selected = null;
            vm.Selected = project;
        }
        else if (mode == "aba-password")
        {
            vm.ProtectedExportPassword = "different-secret";
        }
        else if (mode == "actor-switch")
        {
            session.ProfileChoice = session.Profiles[1];
            Assert.Empty(vm.ProtectedExportPassword);
        }
        else
        {
            vm.Dispose();
            Assert.Empty(vm.ProtectedExportPassword);
        }

        releasePreview.TrySetResult(Json(preview, PlatformJsonContext.Default.ProjectExportPreviewDto));
        await task;

        Assert.Equal(0, snapshotCalls);
        Assert.Equal(0, destination.Saves);
        Assert.DoesNotContain(project.Id.ToString(), vm.Status);
    }

    [AvaloniaFact]
    public async Task HeadlessUiExposesAccessibleUnboundedPasswordFieldWithRevealAndButtonTargetSlot()
    {
        Directory.CreateDirectory(_directory);
        var destination = Path.Combine(_directory, "ui-saved.aquavelle-project");
        var storageFile = new FakeStorageFile(new Uri(destination));
        var archiveFiles = new WorkspaceArchiveFiles(() => new FakeStorageProvider(storageFile.AsStorageFile()).AsStorageProvider());

        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        var project = SampleProject(session);
        ConfigureExportGateway(gateway, project, SamplePreview(project), SampleSnapshot(project, session.Account!.AccountId));

        var locale = new AppLocaleService(Path.Combine(_directory, "ui-lang.json"));
        var workspace = new PlatformWorkspace(
            locale,
            session,
            new UnusedLocalWorkspace(),
            new UnusedRecoveryArchives(),
            archiveFiles,
            new NoAttachments(),
            new NoPlayback(),
            new ConnectedDraftStore(new InMemorySecureStorage(), Path.Combine(_directory, "ui-drafts")));
        var profile = new LocalProfileViewModel(new FakeAppInfo(), new FakeDbInit(), new FakeProfiles(), new FakeAccessibility(), NullLogger<LocalProfileViewModel>.Instance);
        var main = new MainViewModel(profile, new AppearanceViewModel(new InMemoryPreferences(), new ManualVisualEnvironment()), workspace);
        var shell = new WorkspaceShell();
        var window = new Window { Width = 1100, Height = 900, Content = shell };
        Task? exportTask = null;
        Exception? first = null;
        try
        {
            shell.PublishSource(main, moduleViewFactory: ViewLocator.CreateOwnedModule);
            Assert.True(main.Navigate("projects"));
            window.Show();
            Settle(window);

            var view = window.GetVisualDescendants().OfType<CloudProjectsView>().Single();
            Assert.Equal(4, view.GetVisualDescendants().OfType<Button>().Count(b => b.Content is Aquavelle.Presentation.Controls.ActionLabel));

            var field = Assert.IsType<PasswordField>(view.FindControl<PasswordField>("ProtectedProjectExportPasswordField"));
            var button = Assert.IsType<Button>(view.FindControl<Button>("ExportProtectedProjectAction"));
            var slot = Assert.IsType<PresentationCommandSlot>(button.Command);
            Assert.Null(button.CommandParameter);
            Assert.Contains(view.GetCommandTargetDeclarations(),
                d => ReferenceEquals(d.Target, button) && ReferenceEquals(d.ReadCommand(workspace.Projects), workspace.Projects.ExportProtectedProjectCommand));
            Assert.Equal(AppText.Get("ui.project.export.protected.action"), AutomationProperties.GetName(button));

            // Masked by default, AllowReveal enabled, 48px touch target, accessible names, no MaxLength cap.
            Assert.True(field.AllowReveal);
            Assert.False(field.IsRevealed);
            Assert.Equal('•', field.EffectivePasswordChar);
            var inputBox = field.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PART_TextBox");
            var revealToggle = field.GetVisualDescendants().OfType<ToggleButton>().Single(t => t.Name == "PART_RevealToggle");
            Assert.Equal(0, inputBox.MaxLength);
            Assert.Equal(AppText.Get("ui.project.export.password.label"), AutomationProperties.GetName(inputBox));
            Assert.Equal(AppText.Get("ui.project.export.password.reveal"), AutomationProperties.GetName(revealToggle));
            Assert.True(revealToggle.MinWidth >= DesignMetrics.MinTouchSize);
            Assert.True(revealToggle.MinHeight >= DesignMetrics.MinTouchSize);

            revealToggle.IsChecked = true;
            Settle(window);
            Assert.True(field.IsRevealed);
            Assert.Equal('\0', field.EffectivePasswordChar);
            Assert.Equal(AppText.Get("ui.project.export.password.hide"), AutomationProperties.GetName(revealToggle));

            workspace.Projects.Projects.Add(project);
            workspace.Projects.Selected = project;

            // Verify UI input allows >4096 bytes through to EncodePassword refusal.
            inputBox.Text = new string('x', 4097);
            Settle(window);
            Assert.Equal(4097, workspace.Projects.ProtectedExportPassword.Length);
            new ButtonAutomationPeer(button).Invoke();
            exportTask = Assert.IsAssignableFrom<Task>(workspace.Projects.ExportProtectedProjectCommand.ExecutionTask);
            await exportTask;
            Settle(window);
            Assert.Equal(AppText.Get("ui.project.export.password.too.long"), workspace.Projects.Status);
            Assert.False(File.Exists(destination));

            // Now enter valid password via UI input and export via ButtonAutomationPeer.
            inputBox.Text = "  UI password 123  ";
            Settle(window);
            Assert.Equal("  UI password 123  ", workspace.Projects.ProtectedExportPassword);
            new ButtonAutomationPeer(button).Invoke();
            exportTask = Assert.IsAssignableFrom<Task>(workspace.Projects.ExportProtectedProjectCommand.ExecutionTask);
            await exportTask;
            Settle(window);

            Assert.Equal(AppText.Get("ui.project.export.protected.saved"), workspace.Projects.Status);
            Assert.Empty(workspace.Projects.ProtectedExportPassword);
            Assert.True(File.Exists(destination));

            // Old command slot cannot execute after module switch ABA.
            Assert.True(main.Navigate("about"));
            Settle(window);
            Assert.False(slot.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        finally
        {
            var failures = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            if (exportTask is not null)
            {
                try { await exportTask; }
                catch (Exception error) { failures.Attempt(() => throw error); }
            }
            failures.Attempt(window.Close);
            failures.Attempt(main.Dispose);
            failures.ThrowIfFailed();
        }
    }

    private static async Task<HttpResponseMessage> WaitAsync(Task<HttpResponseMessage> inner, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        _ = inner.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) tcs.TrySetResult(t.Result);
            else if (t.IsFaulted) tcs.TrySetException(t.Exception!.InnerExceptions);
            else tcs.TrySetCanceled();
        }, TaskScheduler.Default);
        return await tcs.Task;
    }

    private static void ConfigureExportGateway(TestGateway gateway, ProjectDto project, ProjectExportPreviewDto preview, ProjectExportSnapshotDto snapshot)
    {
        gateway.Route = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == $"/api/v1/app-services/projects/{project.Id:D}/export-scope")
                return Task.FromResult(Json(preview, PlatformJsonContext.Default.ProjectExportPreviewDto));
            if (path == $"/api/v1/app-services/projects/{project.Id:D}/export-snapshot")
                return Task.FromResult(Json(snapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto));
            return null;
        };
    }

    private static HttpResponseMessage Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, typeInfo), Encoding.UTF8, "application/json")
        };

    private async Task<CloudSessionViewModel> CreateSignedInSessionAsync(TestClock clock, TestGateway handler)
    {
        var session = new CloudSessionViewModel(new TestAuthorization(clock), Path.Combine(_directory, "gateway-" + Guid.NewGuid() + ".json"),
            uri => new HttpClient(handler) { BaseAddress = uri }, clock)
        {
            Gateway = "https://gateway.example/",
            Issuer = "https://gateway.example",
            ClientId = "native",
            RedirectUri = "http://127.0.0.1:54123/oauth/callback"
        };
        await session.ConfigureCommand.ExecuteAsync(null);
        await session.SignInCommand.ExecuteAsync(null);
        Assert.True(session.IsSignedIn);
        return session;
    }

    private static ProjectDto SampleProject(CloudSessionViewModel session) => new(
        Guid.NewGuid(), session.CurrentProfile!.Id, "Protected Export Fixture", "Desc", "Private notes", "Private plan", "en", 7, DateTimeOffset.UnixEpoch,
        [new(Guid.NewGuid(), "Saved task", false)],
        [new(Guid.NewGuid(), "Observation", 3.5, "m", "Notes", DateTimeOffset.UnixEpoch)], []);

    private static ProjectExportPreviewDto SamplePreview(ProjectDto project) => new(
        project.OwnerProfileId, project.Id, project.Revision, project.UpdatedAtUtc,
        project.Tasks.Length, project.Observations.Length, [], false);

    private static ProjectExportSnapshotDto SampleSnapshot(ProjectDto project, Guid accountId) => new(
        ProjectSnapshotInspector.Format, 1, accountId, project.OwnerProfileId, project.Id, project.Revision,
        project.UpdatedAtUtc, DateTimeOffset.UnixEpoch,
        new(project.Name, project.Description, project.Notes, project.Plan, project.Language, project.Tasks, project.Observations, []),
        new(true, true, true, true, false, false, false, false));

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class LegacyOnlyArchiveFiles : IWorkspaceArchiveFiles
    {
        internal int LegacySaves { get; private set; }
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default)
        {
            LegacySaves++;
            return Task.FromResult(new WorkspaceArchiveExportResult(true));
        }
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class CapturingArchiveFiles : IWorkspaceArchiveFiles
    {
        internal int Saves { get; private set; }
        internal bool SavedResult { get; set; } = true;
        internal Exception? CleanupFailure { get; set; }
        internal Exception? ThrowOnSave { get; set; }
        internal byte[]? LastBytes { get; private set; }

        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) =>
            throw new NotSupportedException("Must select ProtectedConnectedProject export kind.");

        public async Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, WorkspaceExportKind kind, CancellationToken ct = default)
        {
            Assert.Equal(WorkspaceExportKind.ProtectedConnectedProject, kind);
            Saves++;
            using var copy = new MemoryStream();
            await encryptedArchive.CopyToAsync(copy, ct);
            LastBytes = copy.ToArray();
            if (ThrowOnSave is not null) throw ThrowOnSave;
            return new WorkspaceArchiveExportResult(SavedResult, CleanupFailure);
        }

        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class TrackingStream(byte[] bytes) : Stream
    {
        private int _position;
        public int Reads { get; private set; }
        public Action? AfterFirstRead { get; init; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            var count = Math.Min(Math.Min(4, buffer.Length), bytes.Length - _position);
            bytes.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            if (Reads == 1) AfterFirstRead?.Invoke();
            return ValueTask.FromResult(count);
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FakeStorageFile(Uri path)
    {
        public IStorageFile AsStorageFile() => StorageTestProxy.Wrap<IStorageFile>(this);
        public string Name => "project.aquavelle-project";
        public Uri Path => path;
        public bool CanBookmark => false;
        public int WriteOpens { get; private set; }
        public int Disposals { get; private set; }
        public Task<Stream> OpenWriteAsync() { WriteOpens++; throw new InvalidOperationException("Must not open directly."); }
        public Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
        public void Dispose() { Disposals++; }
    }

    private sealed class FakeStorageProvider(IStorageFile? file)
    {
        public IStorageProvider AsStorageProvider() => StorageTestProxy.Wrap<IStorageProvider>(this);
        public FilePickerSaveOptions? LastSaveOptions { get; private set; }
        public bool CanSave => true;
        public bool CanOpen => false;
        public bool CanPickFolder => false;
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options)
        {
            LastSaveOptions = options;
            return Task.FromResult(file);
        }
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri path) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri path) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder folder) => throw new NotSupportedException();
    }

    private sealed class TestClock : TimeProvider
    {
        private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class TestAuthorization(TestClock clock) : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) =>
            Task.FromResult(new CloudSessionTokens("initial", "refresh", clock.GetUtcNow().AddMinutes(10)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) =>
            Task.FromResult(new CloudSessionTokens("renewed", "rotated", clock.GetUtcNow().AddMinutes(10)));
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestGateway : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>?>? Route { get; set; }
        private readonly AccountDto _account = new()
        {
            AccountId = Guid.NewGuid(),
            DisplayName = "Exporter",
            Permissions = [],
            FamilyPolicy = new() { IsMinor = false, CanPublish = true, HostedAiEligible = true },
            Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Personal" }, new() { Id = Guid.NewGuid(), DisplayName = "Team" }]
        };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Route?.Invoke(request, ct) is { } routed) return routed;
            if (request.RequestUri!.AbsolutePath.EndsWith("/revoke", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(_account, PlatformJsonContext.Default.AccountDto), Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class UnusedRecoveryArchives : IWorkspaceArchiveService, IDisposable
    {
        internal int Calls { get; private set; }
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) { Calls++; throw new NotSupportedException(); }
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) { Calls++; throw new NotSupportedException(); }
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) { Calls++; throw new NotSupportedException(); }
        public void Dispose() { }
    }

    private sealed class UnusedLocalWorkspace : ILocalWorkspaceService
    {
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([]);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoAttachments : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoPlayback : IMediaPlayback
    {
        public MediaPlaybackAvailability Availability => new(false, "Unused");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class InMemorySecureStorage : ISecureStorageService
    {
        private readonly Dictionary<string, string> _values = [];
        public Task<string?> GetAsync(string key) => Task.FromResult(_values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value) { _values[key] = value; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) => Task.FromResult(_values.Remove(key));
    }

    private sealed class FakeAppInfo : IAppInfoService
    { public AppStatusDto GetStatus() => new("Aquavelle", "0.2.0", "/synthetic/app.db"); }

    private sealed class FakeDbInit : IDatabaseInitializationService
    { public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask; }

    private sealed class FakeProfiles : ILocalProfileService
    {
        private readonly AppProfileDto _value = new(Guid.NewGuid(), "Local", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_value);
        public Task<AppProfileDto> SaveAsync(string name, Currency currency, CancellationToken ct = default) => Task.FromResult(_value);
    }

    private sealed class FakeAccessibility : IAccessibilityService
    { public double FontScale => 1; public event EventHandler? FontScaleChanged { add { } remove { } } }

    private sealed class InMemoryPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences value, CancellationToken ct = default) => Task.CompletedTask;
    }
}
