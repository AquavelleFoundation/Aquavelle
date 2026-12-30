// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Tests.Features.Workspace;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Recovery;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Recovery;

public sealed class RemainingFamiliesOrderedFailureCustodyTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "Aquavelle-remaining-ordered-failure-" + Guid.NewGuid().ToString("N"));

    private static void VerifyOrderedFailureBorrowAck<TInput>(
        FormRecoverySession<TInput> recovery,
        FormRecoverySession<TInput>.OriginalAction action,
        object owner,
        object borrower,
        Func<bool> getReturned,
        Func<bool> getKnownFailedReturned,
        Func<FormRecoverySession<TInput>.SnapshotBorrow?> getBorrow,
        Func<Exception?> getFailure,
        Action<FormRecoverySession<TInput>.SnapshotBorrow, Exception> bindFailedReaderState,
        Func<Exception, FormRecoveryFailure[], bool> tryAcknowledge)
        where TInput : class
    {
        Assert.True(getReturned());
        Assert.Null(getBorrow());
        Assert.False(getKnownFailedReturned());

        Assert.True(recovery.TryBorrowCapturedSnapshot(action, owner, borrower, out var borrow));
        Assert.NotNull(borrow);

        var failure = new IOException("Simulated captured-snapshot reader failure");
        recovery.RecordSnapshotBorrowFailure(borrow!, borrower, failure);
        bindFailedReaderState(borrow!, failure);

        // Clean 3-argument return must refuse a failed borrow.
        Assert.False(recovery.TryReturnSnapshotBorrow(borrow!, owner, borrower));
        // Wrong error, empty ordered failures, or mismatched receiver must refuse and keep borrow held.
        Assert.False(tryAcknowledge(new InvalidOperationException("Mismatched failure"), [new FormRecoveryFailure(borrower, failure)]));
        Assert.False(tryAcknowledge(failure, []));
        Assert.False(tryAcknowledge(failure, [new FormRecoveryFailure(new object(), failure)]));
        Assert.Same(borrow, getBorrow());
        Assert.Same(failure, getFailure());
        Assert.False(getKnownFailedReturned());
        Assert.False(getReturned());

        // Exact ordered failure ACK returns custody cleanly without forging a clean read or retiring the frame.
        Assert.True(tryAcknowledge(failure, [new FormRecoveryFailure(borrower, failure)]));
        Assert.True(getKnownFailedReturned());
        Assert.Null(getBorrow());
        Assert.False(getReturned());
        Assert.False(action.IsExplicitlyRetired);

        // Replay must refuse once already acknowledged.
        Assert.False(tryAcknowledge(failure, [new FormRecoveryFailure(borrower, failure)]));
    }

    [AvaloniaFact]
    public async Task R1060_ContentOrderedFailureAck_HoldsMismatchAndClearsOnExactAck_And_ExplicitRelinquishAfterDispose()
    {
        var clock = new Clock();
        var gateway = new Gateway();
        using var session = await CreateSessionAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var editor = new DocumentsViewModel(
            session,
            review,
            new AppLocaleService(Path.Combine(_directory, "content-" + Guid.NewGuid().ToString("N") + ".json")),
            new NoFiles(),
            new NoPlayback(),
            ["news"]);

        editor.NewDocument();
        editor.Body = "Ordered failure content body";
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/documents", StringComparison.Ordinal)
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))
            : null;
        await editor.SaveDraftCommand.ExecuteAsync(null);
        var work = Assert.Single(editor.ContentSubmissions);
        var prefix = work.CapturePrefix;

        VerifyOrderedFailureBorrowAck(
            work.OriginalRecovery,
            work.Frame!,
            editor,
            work,
            () => prefix.InputReadReturned,
            () => prefix.InputReadKnownFailedReturned,
            () => prefix.InputReadBorrow,
            () => prefix.InputReadFailure,
            (borrow, error) =>
            {
                prefix.InputReadReturned = false;
                prefix.InputReadBorrow = borrow;
                prefix.InputReadFailure = error;
            },
            (first, ordered) => editor.TryAcknowledgeContentInputReadFailure(work, first, ordered));

        Assert.False(editor.TryRelinquishClosedContentInput(out _));
        editor.Dispose();
        Assert.Null(editor.ClosedSnapshotFailure);
        Assert.True(work.OriginalRecovery.TryGetOwnedInputStamp(out _));
        Assert.True(editor.TryRelinquishClosedContentInput(out var receipt));
        Assert.NotNull(receipt);
        Assert.False(work.OriginalRecovery.TryGetOwnedInputStamp(out _));
        Assert.False(editor.TryRelinquishClosedContentInput(out _));
        Assert.False(work.Frame!.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task R1060_ConnectedAssistantOrderedFailureAck_HoldsMismatchAndClearsOnExactAck_And_DisposeRelinquishes()
    {
        var clock = new Clock();
        var gateway = new Gateway();
        using var session = await CreateSessionAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var editor = new ConnectedAssistantViewModel(
            session,
            review,
            new AppLocaleService(Path.Combine(_directory, "assistant-" + Guid.NewGuid().ToString("N") + ".json")),
            new NoFiles());

        editor.Provider = new()
        {
            Id = "original-provider",
            DisplayName = "Original",
            Available = true,
            SupportsImages = true,
            Hosting = "private",
            PrivacyStatus = "fixture",
            Languages = ["en"],
            ModelId = "model",
            ModelRevision = "revision",
            Recipients = new(1, new string('a', 64), "https://model.invalid", null, false, false)
        };
        editor.Prompt = "Ordered failure assistant prompt";
        editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/runs", StringComparison.Ordinal)
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))
            : null;
        await editor.RunAssistantCommand.ExecuteAsync(null);
        var work = Assert.Single(editor.AssistantCustody);

        VerifyOrderedFailureBorrowAck(
            editor.FormRecovery,
            work.Frame!,
            editor,
            work,
            () => work.InputReadReturned,
            () => work.InputReadKnownFailedReturned,
            () => work.InputReadBorrow,
            () => work.InputReadFailure,
            (borrow, error) =>
            {
                work.InputReadReturned = false;
                work.InputReadBorrow = borrow;
                work.InputReadFailure = error;
            },
            (first, ordered) => editor.TryAcknowledgeAssistantInputReadFailure(work, first, ordered));

        Assert.False(editor.TryRelinquishClosedAssistantInput(out _));
        editor.Dispose();
        Assert.Null(editor.ClosedSnapshotFailure);
        Assert.False(editor.FormRecovery.TryGetOwnedInputStamp(out _));
        Assert.False(editor.TryRelinquishClosedAssistantInput(out _));
        Assert.False(work.Frame!.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task R1060_LocalWorkspaceSaveAndSavedCreateCheckOrderedFailureAck_HoldMismatchAndClearOnExactAck_And_ExplicitRelinquishAfterDispose(bool savedCreateCheck)
    {
        var service = new FailingWorkspaceService();
        using var vm = new LocalWorkspaceViewModel(service, new NoFiles());
        vm.ProjectTitle = "Ordered failure workspace project";
        await vm.SaveProjectCommand.ExecuteAsync(null);
        var save = Assert.IsType<LocalWorkspaceViewModel.LocalSaveOperation>(vm.LastSaveOperation);

        if (!savedCreateCheck)
        {
            VerifyOrderedFailureBorrowAck(
                save.OriginalRecovery,
                save.Frame,
                vm,
                save,
                () => save.InputReadReturned,
                () => save.InputReadKnownFailedReturned,
                () => save.InputReadBorrow,
                () => save.InputReadFailure,
                (borrow, error) =>
                {
                    save.InputReadReturned = false;
                    save.InputReadBorrow = borrow;
                    save.InputReadFailure = error;
                },
                (first, ordered) => vm.TryAcknowledgeWorkspaceSaveInputReadFailure(save, first, ordered));

            Assert.False(vm.TryRelinquishClosedWorkspaceInput(out _));
            vm.Dispose();
            Assert.Null(vm.ClosedSnapshotFailure);
            Assert.True(vm.FormRecovery.TryGetOwnedInputStamp(out _));
            Assert.True(vm.TryRelinquishClosedWorkspaceInput(out var saveReceipt));
            Assert.NotNull(saveReceipt);
            Assert.False(vm.FormRecovery.TryGetOwnedInputStamp(out _));
            Assert.False(vm.TryRelinquishClosedWorkspaceInput(out _));
            Assert.False(save.Frame.IsExplicitlyRetired);
        }
        else
        {
            await vm.CheckSavedCreateCommand.ExecuteAsync(null);
            var check = Assert.IsType<LocalWorkspaceViewModel.SavedCreateCheck>(vm.LastSavedCreateCheck);

            VerifyOrderedFailureBorrowAck(
                check.OriginalRecovery,
                check.Frame,
                vm,
                check,
                () => check.InputReadReturned,
                () => vm.IsSavedCreateInputReadKnownFailedReturned(check),
                () => check.InputReadBorrow,
                () => check.InputReadFailure,
                (borrow, error) =>
                {
                    check.InputReadReturned = false;
                    check.InputReadBorrow = borrow;
                    check.InputReadFailure = error;
                },
                (first, ordered) => vm.TryAcknowledgeSavedCreateInputReadFailure(check, first, ordered));

            Assert.False(vm.TryRelinquishClosedWorkspaceInput(out _));
            vm.Dispose();
            Assert.Null(vm.ClosedSnapshotFailure);
            Assert.True(vm.FormRecovery.TryGetOwnedInputStamp(out _));
            Assert.True(vm.TryRelinquishClosedWorkspaceInput(out var checkReceipt));
            Assert.NotNull(checkReceipt);
            Assert.False(vm.FormRecovery.TryGetOwnedInputStamp(out _));
            Assert.False(vm.TryRelinquishClosedWorkspaceInput(out _));
            Assert.False(check.Frame.IsExplicitlyRetired);
        }
    }

    [AvaloniaFact]
    public async Task R1060_LocalProfileOrderedFailureAck_HoldsMismatchAndClearsOnExactAck_And_ExplicitRelinquishAfterDispose()
    {
        var service = new FailingProfileService();
        using var profile = new LocalProfileViewModel(
            new TestAppInfo(),
            new TestDbInit(),
            service,
            new TestAccessibility(),
            NullLogger<LocalProfileViewModel>.Instance);
        await profile.InitializeCommand.ExecuteAsync(null);

        profile.DisplayName = "Ordered failure profile name";
        await profile.SaveCommand.ExecuteAsync(null);
        var work = Assert.IsType<LocalProfileViewModel.ProfileSaveOperation>(profile.LastSaveOperation);

        VerifyOrderedFailureBorrowAck(
            work.OriginalRecovery,
            work.Frame,
            profile,
            work,
            () => work.InputReadReturned,
            () => work.InputReadKnownFailedReturned,
            () => work.InputReadBorrow,
            () => work.InputReadFailure,
            (borrow, error) =>
            {
                work.InputReadReturned = false;
                work.InputReadBorrow = borrow;
                work.InputReadFailure = error;
            },
            (first, ordered) => profile.TryAcknowledgeProfileInputReadFailure(work, first, ordered));

        Assert.False(profile.TryRelinquishClosedProfileInput(out _));
        profile.Dispose();
        Assert.Null(profile.ClosedSnapshotFailure);
        Assert.True(profile.FormRecovery.TryGetOwnedInputStamp(out _));
        Assert.True(profile.TryRelinquishClosedProfileInput(out var receipt));
        Assert.NotNull(receipt);
        Assert.False(profile.FormRecovery.TryGetOwnedInputStamp(out _));
        Assert.False(profile.TryRelinquishClosedProfileInput(out _));
        Assert.False(work.Frame.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task R1060_LanguageOrderedFailureAck_HoldsMismatchAndClearsOnExactAck_And_DisposeRelinquishesWithoutDroppingAtBeginStop()
    {
        var locale = new AppLocaleService(Path.Combine(_directory, "language-" + Guid.NewGuid().ToString("N"), "language.json"));
        using var editor = new LanguageViewModel(locale, new NoFiles());
        editor.UiLanguage = "fr";
        editor.UnitSystem = "not-a-unit-system";
        await editor.SaveCommand.ExecuteAsync(null);
        var work = Assert.IsType<LanguageViewModel.LanguageSaveOperation>(editor.LastFormSave);

        VerifyOrderedFailureBorrowAck(
            work.OriginalRecovery,
            work.Frame!,
            editor,
            work,
            () => work.InputReadReturned,
            () => work.InputReadKnownFailedReturned,
            () => work.InputReadBorrow,
            () => work.InputReadFailure,
            (borrow, error) =>
            {
                work.InputReadReturned = false;
                work.InputReadBorrow = borrow;
                work.InputReadFailure = error;
            },
            (first, ordered) => editor.TryAcknowledgeLanguageInputReadFailure(work, first, ordered));

        Assert.False(editor.TryRelinquishClosedLanguageInput(out _));
        var stopCleanup = new PresentationCleanup();
        var stop = editor.BeginStop(stopCleanup);
        stopCleanup.ThrowIfFailed();
        await stop;
        // BeginStop closes input without dropping active closed snapshot before terminal disposal.
        Assert.True(editor.FormRecovery.TryGetOwnedInputStamp(out _));

        editor.Dispose();
        Assert.Null(editor.ClosedSnapshotFailure);
        Assert.False(editor.FormRecovery.TryGetOwnedInputStamp(out _));
        Assert.False(editor.TryRelinquishClosedLanguageInput(out _));
        Assert.False(work.Frame!.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task R1060_AppearanceOrderedFailureAck_HoldsMismatchAndClearsOnExactAck_And_DisposeRelinquishes()
    {
        var store = new FailingPreferenceStore();
        using var bridge = new AppearanceFormRecoveryStoreBridge(store);
        using var owner = new AppearanceViewModel(bridge, new ManualVisualEnvironment());
        bridge.Attach(owner);
        await owner.InitializeAsync();

        owner.Appearance = AppearanceMode.Dark;
        await owner.OriginalCoalescedSaveTask!;
        var work = Assert.Single(bridge.Saves);

        VerifyOrderedFailureBorrowAck(
            bridge.Session,
            work.Action,
            owner,
            work,
            () => work.InputReadReturned,
            () => work.InputReadKnownFailedReturned,
            () => work.InputReadBorrow,
            () => work.InputReadFailure,
            (borrow, error) =>
            {
                work.InputReadReturned = false;
                work.InputReadBorrow = borrow;
                work.InputReadFailure = error;
            },
            (first, ordered) => bridge.TryAcknowledgeAppearanceInputReadFailure(work, first, ordered));

        Assert.False(bridge.TryRelinquishClosedAppearanceInput(out _));
        await owner.BeginStop();
        Assert.True(bridge.Session.TryGetOwnedInputStamp(out _));

        bridge.Dispose();
        Assert.Null(bridge.ClosedSnapshotFailure);
        Assert.False(bridge.Session.TryGetOwnedInputStamp(out _));
        Assert.False(bridge.TryRelinquishClosedAppearanceInput(out _));
        Assert.False(work.Action.IsExplicitlyRetired);
    }

    private async Task<CloudSessionViewModel> CreateSessionAsync(Authorization auth, Clock clock, Gateway handler)
    {
        var session = new CloudSessionViewModel(
            auth,
            Path.Combine(_directory, "gateway-" + Guid.NewGuid().ToString("N") + ".json"),
            uri => new HttpClient(handler) { BaseAddress = uri },
            clock)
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

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    private sealed class NoFiles : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoPlayback : IMediaPlayback
    {
        public MediaPlaybackAvailability Availability => new(false, "Not used by ordered failure custody tests.");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Clock : TimeProvider
    {
        private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class Authorization(Clock clock) : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult(new CloudSessionTokens("initial", "refresh", clock.GetUtcNow().AddMinutes(1)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Gateway : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>?>? Route { get; set; }
        private readonly AccountDto _account = new()
        {
            AccountId = Guid.NewGuid(),
            DisplayName = "Test",
            Permissions = ["platform.moderate"],
            FamilyPolicy = new() { IsMinor = false, CanPublish = true, HostedAiEligible = true },
            Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Personal" }]
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Route?.Invoke(request, ct) is { } routed) return routed;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(_account, PlatformJsonContext.Default.AccountDto),
                    System.Text.Encoding.UTF8,
                    "application/json")
            });
        }
    }

    private sealed class FailingWorkspaceService : ILocalWorkspaceService
    {
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
            => Task.FromException<IReadOnlyList<LocalProjectDto>>(new IOException("Workspace read offline"));
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
            => Task.FromException<LocalProjectDto>(new IOException("Workspace save offline"));
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([]);
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class FailingProfileService : ILocalProfileService
    {
        private readonly AppProfileDto _initial = new(Guid.NewGuid(), "Original profile", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_initial);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default)
            => Task.FromException<AppProfileDto>(new IOException("Profile save offline"));
    }

    private sealed class TestAppInfo : IAppInfoService
    {
        public AppStatusDto GetStatus() => new("Aquavelle", "0.1.0", "/temporary/aquavelle.db");
    }

    private sealed class TestDbInit : IDatabaseInitializationService
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestAccessibility : IAccessibilityService
    {
        public double FontScale => 1;
        public event EventHandler? FontScaleChanged { add { } remove { } }
    }

    [AvaloniaFact]
    public async Task R1060_PlatformWorkspace_BeginStop_Then_Dispose_Drains_All_Enrolled_Recovery_And_Storage_Custody()
    {
        var clock = new Clock();
        var auth = new Authorization(clock);
        var gateway = new Gateway();
        using var session = await CreateSessionAsync(auth, clock, gateway);
        var workspaceRoot = Path.Combine(_directory, "workspace-drain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspaceRoot);
        var archives = new DrainArchives();
        var workspace = new PlatformWorkspace(
            new AppLocaleService(Path.Combine(workspaceRoot, "lang.json")),
            session,
            new DrainWorkspaceService(),
            archives,
            archives,
            new DrainAttachmentFiles(),
            new NoPlayback(),
            new ConnectedDraftStore(new DrainSecureStorage(), Path.Combine(workspaceRoot, "drafts")));

        try
        {
            workspace.Atlas.NewDocument();
            workspace.Atlas.Title = "Drain Atlas draft";
            workspace.Ask.Prompt = "Drain Ask prompt";
            workspace.Grove.PostBody = "Drain Grove post";
            workspace.Market.NewDraft();
            workspace.Market.Name = "Drain Market listing";
            workspace.Local.ProjectTitle = "Drain local project";
            workspace.Language.ContentLanguage = "ta";

            await workspace.Recovery.InspectProjectSnapshotCommand.ExecuteAsync(null);
            Assert.True(workspace.Recovery.HasSnapshotInspection);
            Assert.NotNull(workspace.Recovery.SelectedInputWork);

            var stopFailures = new PresentationCleanup();
            await workspace.BeginStop(stopFailures);
            stopFailures.ThrowIfFailed();
            workspace.Dispose();

            Assert.False(workspace.Recovery.HasSnapshotInspection);
            Assert.Null(workspace.Recovery.SnapshotInspection);
            Assert.Empty(workspace.Recovery.SnapshotInspectionFileName);
            Assert.Null(workspace.Recovery.SelectedInputWork);
            Assert.Null(workspace.Moderation.LastReviewWork);
            Assert.Null(workspace.Moderation.FirstFailedReviewWork);
            Assert.Null(workspace.Moderation.ReviewCaptureFailure);
            Assert.Empty(workspace.Moderation.Rows);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    private sealed class DrainSecureStorage : ISecureStorageService
    {
        private readonly Dictionary<string, string> _values = [];
        public Task<string?> GetAsync(string key) => Task.FromResult(_values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value) { _values[key] = value; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) => Task.FromResult(_values.Remove(key));
    }

    private sealed class DrainWorkspaceService : ILocalWorkspaceService
    {
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([]);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
            => Task.FromResult(new LocalProjectDto(id ?? Guid.NewGuid(), title, description, DateTime.UtcNow, DateTime.UtcNow));
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([]);
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default)
            => Task.FromResult(new WorkspaceEntryDto(id ?? Guid.NewGuid(), projectId, kind, title, body, isCompleted, DateTime.UtcNow, DateTime.UtcNow));
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class DrainArchives : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => Task.CompletedTask;
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default)
            => Task.FromResult(new WorkspaceArchiveExportResult(false));
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => Task.FromResult<Stream?>(null);
    }

    private sealed class DrainAttachmentFiles : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => Task.FromResult<ChosenAttachment?>(
            new ChosenAttachment("untrusted.aqv", "application/json", new MemoryStream(LocalProjectSnapshotInspectionTests.ProducerBytes(), writable: false)));
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class FailingPreferenceStore : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default)
            => Task.FromException(new IOException("Appearance store offline"));
    }
}
