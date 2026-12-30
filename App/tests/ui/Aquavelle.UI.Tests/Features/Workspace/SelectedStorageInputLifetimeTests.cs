// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.Net;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Avalonia.Platform.Storage;
using Innvt.Framework.Avalonia.Presentation;

// Managed synthetic selected files/streams and existing VM/HTTP receivers only.
// No native picker, real archive/DB, provider, font, OS release or durability proof.
namespace Aquavelle.UI.Tests.Features.Workspace
{
    public sealed class SelectedStorageInputLifetimeTests
    {
        [Theory]
        [InlineData(false, false)] [InlineData(false, true)]
        [InlineData(true, false)] [InlineData(true, true)]
        public async Task ChosenAttachmentAttemptsStreamAndOwnerOnceInOriginalOrder(bool synchronousFailure, bool ownerFails)
        {
            var events = new List<string>(); var first = new IOException("stream release"); var second = new IOException("file release");
            var stream = new InputStream(events) { CloseFailure = first, ThrowBeforeCloseReturn = synchronousFailure };
            var owner = new InputOwner(events) { Failure = ownerFails ? second : null };
            var selected = new ChosenAttachment("private.png", "image/png", stream, owner);
            var original = selected.DisposeAsync(); var task = selected.CloseTask;
            var failure = await Assert.ThrowsAnyAsync<Exception>(async () => await original);
            if (ownerFails)
            {
                var ordered = Assert.IsType<SelectedStorageInputCleanupException>(failure);
                Assert.Same(first, ordered.CleanupFailures[0]); Assert.Same(second, ordered.CleanupFailures[1]);
            }
            else Assert.Same(first, failure);
            Assert.Equal(synchronousFailure, selected.OriginalStreamClose is null);
            Assert.True(selected.StreamCloseAttempted); Assert.True(selected.OwnerCloseAttempted);
            Assert.Same(failure, await Assert.ThrowsAnyAsync<Exception>(async () => await selected.DisposeAsync()));
            Assert.Same(task, selected.CloseTask); Assert.Equal(new[] { "stream", "owner" }, events);
            Assert.Equal(1, stream.AsyncCloses); Assert.Equal(1, owner.Closes);
        }

        [Theory]
        [InlineData(false)] [InlineData(true)]
        public async Task StorageWrapperAttemptsBothReleasesAndRetainsOriginalOrderedFailures(bool synchronous)
        {
            var events = new List<string>(); var first = new IOException("inner"); var second = new IOException("picker");
            var stream = new InputStream(events) { CloseFailure = first }; var file = new InputFile(events, stream) { ReleaseFailure = second };
            var selected = new StorageFileStream(stream, file.AsStorageFile());
            SelectedStorageInputCleanupException failure;
            if (synchronous) failure = Assert.Throws<SelectedStorageInputCleanupException>(() => selected.Dispose());
            else failure = await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(async () => await selected.DisposeAsync());
            Assert.Same(first, failure.CleanupFailures[0]); Assert.Same(second, failure.CleanupFailures[1]);
            Assert.True(selected.FileCloseAttempted); Assert.Equal(new[] { "stream", "file" }, events);
            if (synchronous) Assert.Throws<SelectedStorageInputCleanupException>(() => selected.Dispose());
            else await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(async () => await selected.DisposeAsync());
            Assert.Equal(1, stream.AsyncCloses + stream.SyncCloses); Assert.Equal(1, file.Closes);
        }

        [Theory]
        [InlineData(false)] [InlineData(true)]
        public async Task StorageWrapperRefusesReentrantUnreturnedCloseAndAllowsOnlySettledCleanReturn(bool asynchronous)
        {
            var events = new List<string>(); var stream = new InputStream(events); var file = new InputFile(events, stream);
            var selected = new StorageFileStream(stream, file.AsStorageFile()); var reentered = false;
            stream.OnClose = () =>
            {
                reentered = true;
                Assert.Throws<InvalidOperationException>(() => selected.Dispose());
                Assert.Throws<InvalidOperationException>(() => { _ = selected.DisposeAsync(); });
            };
            if (asynchronous) await selected.DisposeAsync(); else selected.Dispose();
            Assert.True(reentered); selected.Dispose(); await selected.DisposeAsync();
            Assert.Equal(1, stream.SyncCloses + stream.AsyncCloses); Assert.Equal(1, file.Closes);
        }

        [Theory]
        [InlineData(false, false)] [InlineData(false, true)]
        [InlineData(true, false)] [InlineData(true, true)]
        public async Task ActualPickerOpenOrCancellationFirstSurvivesSelectedFileCleanup(bool attachment, bool cancellation)
        {
            var events = new List<string>(); var stream = new InputStream(events); var cleanup = new IOException("selected picker close");
            using var token = new CancellationTokenSource();
            Exception first = cancellation ? new OperationCanceledException(token.Token) : new IOException("original open");
            var file = new InputFile(events, stream) { OpenFailure = cancellation ? null : first, ReleaseFailure = cleanup };
            var picker = new InputPicker(file.AsStorageFile()) { OnPick = cancellation ? () => token.Cancel() : null };
            var files = new WorkspaceArchiveFiles(() => picker.AsStorageProvider());
            var failure = await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(async () =>
            {
                if (attachment) await files.ChooseAttachmentAsync(token.Token); else await files.ChooseRestoreAsync(token.Token);
            });
            if (cancellation) Assert.Equal(token.Token, Assert.IsType<OperationCanceledException>(failure.BodyFailure).CancellationToken);
            else Assert.Same(first, failure.BodyFailure);
            Assert.Same(cleanup, Assert.Single(failure.CleanupFailures)); Assert.Equal(1, file.Closes);
            Assert.Equal(cancellation ? 0 : 1, file.Opens); Assert.Equal(0, stream.AsyncCloses + stream.SyncCloses);
        }

        [Theory]
        [InlineData(false)] [InlineData(true)]
        public async Task PickerBodyOnlyFailureRetainsExactExceptionAndCancellationDisposition(bool cancellation)
        {
            var events = new List<string>(); Exception first = cancellation ? new OperationCanceledException() : new IOException("open");
            var file = new InputFile(events, new InputStream(events)) { OpenFailure = first };
            var files = new WorkspaceArchiveFiles(() => new InputPicker(file.AsStorageFile()).AsStorageProvider()); var task = files.ChooseRestoreAsync(TestContext.Current.CancellationToken);
            var actual = await Assert.ThrowsAnyAsync<Exception>(async () => await task);
            Assert.Same(first, actual); Assert.Equal(cancellation, task.IsCanceled); Assert.Equal(1, file.Closes);
        }

        [Theory]
        [InlineData("validation")] [InlineData("read")] [InlineData("cancel")]
        public async Task SelectedBodyFirstPrecedesBothCleanupFailuresAndHeldReceiverCannotReplay(string kind)
        {
            var events = new List<string>(); Exception first = kind switch
            { "validation" => new ArgumentException("original input"), "cancel" => new OperationCanceledException(), _ => new IOException("original read") };
            var second = new IOException("stream close"); var third = new IOException("owner close");
            var stream = new InputStream(events) { CloseFailure = second }; var owner = new InputOwner(events) { Failure = third };
            var chosen = new ChosenAttachment("private.png", "image/png", stream, owner); var files = new InputFiles(chosen);
            SelectedStorageInputUse? latest = null; var work = SelectedStorageInputUse.Begin(ref latest);
            Task originalBody = Task.FromException(first);
            var actual = work.UseAttachmentAsync(files, TestContext.Current.CancellationToken, _ => originalBody);
            var failure = await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(() => actual);
            Assert.Same(first, work.FirstFailure); Assert.Same(originalBody, work.BodyTask); Assert.Same(files.PickerTask, work.PickerTask);
            Assert.Same(chosen, work.SelectedReceiver); Assert.Same(actual, work.UseTask);
            Assert.Same(first, failure.InnerExceptions[0]); Assert.Same(second, failure.InnerExceptions[1]); Assert.Same(third, failure.InnerExceptions[2]);
            Assert.Same(failure, work.OutcomeFailure); Assert.False(work.CloseReturned); Assert.True(work.HasUnknownCleanup);
            Assert.Throws<SelectedStorageInputCleanupException>(() => SelectedStorageInputUse.Begin(ref latest));
            Assert.Same(work, latest); Assert.Equal(1, files.Picks); Assert.Equal(1, stream.AsyncCloses); Assert.Equal(1, owner.Closes);
        }

        [Fact]
        public async Task SynchronousBodyNoTaskFailureRetainsItsOriginalIdentityAndCleanRelease()
        {
            SelectedStorageInputUse? latest = null; var first = new InvalidOperationException("body before task return"); var events = new List<string>();
            var files = new InputFiles(new("private.png", "image/png", new InputStream(events), new InputOwner(events)));
            var work = SelectedStorageInputUse.Begin(ref latest);
            var actual = work.UseAttachmentAsync(files, TestContext.Current.CancellationToken, _ => throw first);
            Assert.Same(first, await Assert.ThrowsAsync<InvalidOperationException>(() => actual));
            Assert.Null(work.BodyTask); Assert.Same(first, work.FirstFailure); Assert.True(work.CloseReturned); Assert.False(work.HasUnknownCleanup);
            Assert.Equal(new[] { "stream", "owner" }, events);
        }

        [Fact]
        public async Task CleanReleaseAfterBodyFailureDoesNotHoldAnotherSelectedInput()
        {
            SelectedStorageInputUse? latest = null; var first = new IOException("ordinary read"); var events = new List<string>();
            var files = new InputFiles(new("one.png", "image/png", new InputStream(events), new InputOwner(events)));
            var original = SelectedStorageInputUse.Begin(ref latest); var task = original.UseAttachmentAsync(files, TestContext.Current.CancellationToken, _ => Task.FromException(first));
            Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => task)); Assert.False(original.HasUnknownCleanup); Assert.True(original.CloseReturned);
            var nextFiles = new InputFiles(new("two.png", "image/png", new InputStream(events), new InputOwner(events)));
            var next = SelectedStorageInputUse.Begin(ref latest); await next.UseAttachmentAsync(nextFiles, TestContext.Current.CancellationToken, _ => Task.CompletedTask);
            Assert.NotSame(original, next); Assert.Equal(1, files.Picks); Assert.Equal(1, nextFiles.Picks);
            var failures = new PresentationCleanup(); await SelectedStorageInputUse.JoinOriginalStopAsync(Task.CompletedTask, failures, () => latest);
            failures.ThrowIfFailed();
        }

        [Fact]
        public async Task PendingOriginalStreamCloseIsJoinedBeforeOwnerAndStopObservation()
        {
            var events = new List<string>(); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cleanup = new IOException("unknown stream close"); var stream = new InputStream(events) { CloseTask = release.Task, OnClose = () => entered.TrySetResult() };
            var owner = new InputOwner(events); var files = new InputFiles(new("one.png", "image/png", stream, owner));
            SelectedStorageInputUse? latest = null; var work = SelectedStorageInputUse.Begin(ref latest);
            var original = work.UseAttachmentAsync(files, TestContext.Current.CancellationToken, _ => Task.CompletedTask); await entered.Task;
            var failures = new PresentationCleanup();
            var stop = SelectedStorageInputUse.JoinOriginalStopAsync(Handled(original), failures, () => latest);
            Assert.False(original.IsCompleted); Assert.False(stop.IsCompleted); Assert.Equal(0, owner.Closes); Assert.True(work.OriginalClose is not null);
            release.SetException(cleanup); await stop;
            Assert.Same(cleanup, Assert.Single(work.CleanupFailures)); Assert.Equal(new[] { "stream", "owner" }, events);
            Assert.ThrowsAny<Exception>(() => failures.ThrowIfFailed()); Assert.Equal(1, owner.Closes);
            static async Task Handled(Task task) { try { await task; } catch (SelectedStorageInputCleanupException) { } }
        }

        [Theory]
        [InlineData(false)] [InlineData(true)]
        public async Task RealRecoveryPreviewRetainsBodyFirstAndFailedReleaseThroughOriginalStop(bool cancellation)
        {
            var events = new List<string>(); Exception first = cancellation ? new OperationCanceledException() : new InvalidDataException("decrypt/preview");
            var second = new IOException("stream"); var third = new IOException("file"); var stream = new InputStream(events) { CloseFailure = second };
            var selected = new StorageFileStream(stream, new InputFile(events, stream) { ReleaseFailure = third }.AsStorageFile());
            var files = new RestoreFiles(selected); var archives = new PreviewArchives { Failure = first };
            using var vm = new WorkspaceRecoveryViewModel(archives, files) { Password = "synthetic password" };
            var command = vm.PreviewCommand.ExecuteAsync(null); await command;
            var work = Assert.IsType<SelectedStorageInputUse>(vm.SelectedInputWork);
            Assert.Same(first, work.FirstFailure); Assert.Same(second, work.CleanupFailures[0]); Assert.Same(third, work.CleanupFailures[1]);
            Assert.Same(selected, work.SelectedReceiver); Assert.False(vm.HasPreview); Assert.Equal("synthetic password", vm.Password);
            Assert.Equal(1, archives.Previews); Assert.Equal(1, files.Picks); var failures = new PresentationCleanup(); await vm.BeginStop(failures);
            Assert.ThrowsAny<Exception>(() => failures.ThrowIfFailed()); Assert.Equal(1, files.Picks);
        }

        [Fact]
        public async Task RealRecoverySuccessRemainsKnownWhenOriginalReleaseFails()
        {
            var events = new List<string>(); var cleanup = new IOException("picker release"); var stream = new InputStream(events);
            var selected = new StorageFileStream(stream, new InputFile(events, stream) { ReleaseFailure = cleanup }.AsStorageFile());
            using var vm = new WorkspaceRecoveryViewModel(new PreviewArchives(), new RestoreFiles(selected)) { Password = "synthetic password" };
            await vm.PreviewCommand.ExecuteAsync(null);
            Assert.True(vm.HasPreview); Assert.Empty(vm.Password); Assert.True(vm.SelectedInputWork!.BodyTask!.IsCompletedSuccessfully);
            Assert.Same(cleanup, Assert.Single(vm.SelectedInputWork.CleanupFailures));
        }

        [AvaloniaTheory]
        [InlineData(false)] [InlineData(true)]
        public async Task RealLocalAttachPreservesServiceFirstOrKnownAttachmentAndUnknownRelease(bool serviceFails)
        {
            var events = new List<string>(); var first = new IOException("original local add"); var cleanup = new IOException("local stream close");
            var service = new AttachmentService { Failure = serviceFails ? first : null };
            var stream = new InputStream(events) { CloseFailure = cleanup }; var files = new InputFiles(new("local.txt", "text/plain", stream, new InputOwner(events)));
            using var vm = new LocalWorkspaceViewModel(service, files);
            vm.ProjectChoice = service.Project; await vm.OpenProjectCommand.ExecuteAsync(null); vm.EntryChoice = service.Entry; await vm.EditEntryCommand.ExecuteAsync(null);
            await vm.AttachCommand.ExecuteAsync(null); var work = vm.SelectedInputWork!;
            Assert.Equal(1, service.Adds); Assert.Same(stream, service.OriginalSource); Assert.Same(cleanup, Assert.Single(work.CleanupFailures));
            if (serviceFails) Assert.Same(first, work.FirstFailure);
            else { Assert.Single(vm.Attachments); Assert.Same(await Assert.IsAssignableFrom<Task<LocalAttachmentDto>>(work.RequestTask), work.ActualReturnedValue); }
            if (serviceFails) Assert.Null(work.UnderlyingServiceTask); else Assert.NotNull(work.UnderlyingServiceTask);
            var failures = new PresentationCleanup(); await vm.BeginStop(failures); Assert.ThrowsAny<Exception>(() => failures.ThrowIfFailed());
            Assert.Equal(1, files.Picks); Assert.Equal(1, stream.AsyncCloses);
        }

        internal sealed class InputStream(List<string> events) : MemoryStream(new byte[] { 1, 2, 3 })
        {
            internal Exception? CloseFailure { get; init; }
            internal bool ThrowBeforeCloseReturn { get; init; }
            internal Task? CloseTask { get; init; }
            internal Action? OnClose { get; set; }
            internal int AsyncCloses { get; private set; }
            internal int SyncCloses { get; private set; }
            public override ValueTask DisposeAsync()
            {
                AsyncCloses++; events.Add("stream"); OnClose?.Invoke();
                if (ThrowBeforeCloseReturn && CloseFailure is { } immediate) throw immediate;
                return new(CloseTask ?? (CloseFailure is { } error ? Task.FromException(error) : Task.CompletedTask));
            }
            protected override void Dispose(bool disposing)
            { if (!disposing) return; SyncCloses++; events.Add("stream"); OnClose?.Invoke(); if (CloseFailure is { } error) throw error; base.Dispose(true); }
        }
        internal sealed class InputOwner(List<string> events) : IDisposable
        {
            internal Exception? Failure { get; init; }
            internal int Closes { get; private set; }
            public void Dispose() { Closes++; events.Add("owner"); if (Failure is { } error) throw error; }
        }
        internal sealed class InputFile(List<string> events, Stream stream)
        {
            internal IStorageFile AsStorageFile() => StorageTestProxy.Wrap<IStorageFile>(this);
            internal Exception? OpenFailure { get; init; }
            internal Exception? ReleaseFailure { get; init; }
            internal int Opens { get; private set; }
            internal int Closes { get; private set; }
            public string Name => "input.aquavelle";
            public Uri Path => new("file:///synthetic/input.aquavelle");
            public bool CanBookmark => false;
            public Task<Stream> OpenReadAsync() { Opens++; if (OpenFailure is { } error) throw error; return Task.FromResult(stream); }
            public Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
            public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
            public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
            public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
            public Task DeleteAsync() => throw new NotSupportedException();
            public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
            public void Dispose() { Closes++; events.Add("file"); if (ReleaseFailure is { } error) throw error; }
        }
        internal sealed class InputPicker(IStorageFile file)
        {
            internal IStorageProvider AsStorageProvider() => StorageTestProxy.Wrap<IStorageProvider>(this);
            internal Action? OnPick { get; init; }
            public bool CanOpen => true; public bool CanSave => false; public bool CanPickFolder => false;
            public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) { OnPick?.Invoke(); return Task.FromResult<IReadOnlyList<IStorageFile>>([file]); }
            public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
            public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options) => throw new NotSupportedException();
            public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
            public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
            public Task<IStorageFile?> TryGetFileFromPathAsync(Uri path) => throw new NotSupportedException();
            public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri path) => throw new NotSupportedException();
            public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder folder) => throw new NotSupportedException();
        }
        internal sealed class InputFiles(ChosenAttachment selected) : ILocalAttachmentFiles
        {
            internal int Picks { get; private set; }
            internal ChosenAttachment Selected { get; set; } = selected;
            internal Action? OnPick { get; set; }
            internal Task<ChosenAttachment?>? PickerTask { get; private set; }
            public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
            { Picks++; OnPick?.Invoke(); PickerTask = Task.FromResult<ChosenAttachment?>(Selected); return PickerTask; }
            public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream content, CancellationToken ct = default) => throw new NotSupportedException();
        }
        private sealed class RestoreFiles(Stream selected) : IWorkspaceArchiveFiles
        {
            internal int Picks { get; private set; }
            public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) { Picks++; return Task.FromResult<Stream?>(selected); }
            public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream content, CancellationToken ct = default) => throw new NotSupportedException();
        }
        private sealed class PreviewArchives : IWorkspaceArchiveService
        {
            internal Exception? Failure { get; init; }
            internal int Previews { get; private set; }
            public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default)
            { Previews++; if (Failure is { } error) throw error; return Task.FromResult(new WorkspaceRestorePreview(new(1, DateTime.UtcNow, new(Guid.NewGuid(), "synthetic", Currency.USD, DateTime.UtcNow), [], []), 0, 0)); }
            public Task ExportAsync(Stream output, string password, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool preferences, CancellationToken ct = default) => throw new NotSupportedException();
        }
        private sealed class AttachmentService : ILocalWorkspaceService
        {
            internal LocalProjectDto Project { get; } = new(Guid.NewGuid(), "saved", "", DateTime.UtcNow, DateTime.UtcNow);
            internal WorkspaceEntryDto Entry { get; }
            internal Exception? Failure { get; init; }
            internal int Adds { get; private set; }
            internal Stream? OriginalSource { get; private set; }
            private LocalAttachmentDto? _attachment;
            internal AttachmentService() { Entry = new(Guid.NewGuid(), Project.Id, WorkspaceEntryKind.Note, "saved note", "", false, DateTime.UtcNow, DateTime.UtcNow); }
            public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([Project]);
            public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid project, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([Entry]);
            public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entry, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>(_attachment is null ? [] : [_attachment]);
            public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entry, string name, string type, Stream source, CancellationToken ct = default)
            { Adds++; OriginalSource = source; if (Failure is { } error) throw error; _attachment = new(Guid.NewGuid(), entry, name, type, 3, DateTime.UtcNow); return Task.FromResult(_attachment); }
            public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid project, WorkspaceEntryKind kind, string title, string body, bool complete, CancellationToken ct = default) => throw new NotSupportedException();
            public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
            public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
            public Task CopyAttachmentAsync(Guid id, Stream output, CancellationToken ct = default) => throw new NotSupportedException();
            public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        }
    }
}

namespace Aquavelle.UI.Tests.Features.Connected
{
    public sealed partial class CloudSessionTests
    {
        [AvaloniaTheory]
        [InlineData("media")] [InlineData("caption")] [InlineData("guardian")] [InlineData("assistant")] [InlineData("proof")]
        public async Task ActualConnectedSelectedInputValidationFirstSurvivesBothReleasesAndStopsWithoutReplay(string consumer)
        {
            var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
            using var review = new ActionReviewViewModel(session); var events = new List<string>();
            var streamFailure = new IOException("original stream release"); var ownerFailure = new IOException("original owner release");
            var stream = new Workspace.SelectedStorageInputLifetimeTests.InputStream(events) { CloseFailure = streamFailure };
            var owner = new Workspace.SelectedStorageInputLifetimeTests.InputOwner(events) { Failure = ownerFailure };
            var files = new Workspace.SelectedStorageInputLifetimeTests.InputFiles(new("unsupported.exe", "application/octet-stream", stream, owner));
            using var vm = SelectedConsumer(consumer, session, review, files);
            await ReviewUploadForFixtureAsync(vm,gateway);
            await SelectedCommand(consumer, vm);
            var work = SelectedWork(vm)!; Assert.IsType<ArgumentException>(work.FirstFailure);
            var first = work.FirstFailure; Assert.Same(streamFailure, work.CleanupFailures[0]); Assert.Same(ownerFailure, work.CleanupFailures[1]);
            var combined = Assert.IsType<SelectedStorageInputCleanupException>(work.OutcomeFailure);
            Assert.Same(first, combined.InnerExceptions[0]); Assert.Same(streamFailure, combined.InnerExceptions[1]); Assert.Same(ownerFailure, combined.InnerExceptions[2]);
            Assert.Equal(new[] { "stream", "owner" }, events); Assert.Equal(1, files.Picks); Assert.Equal(1, gateway.AccountRequests);
            await SelectedCommand(consumer, vm); Assert.Same(work, SelectedWork(vm)); Assert.Equal(1, files.Picks);
            var failures = new PresentationCleanup(); await vm.BeginStop(failures);
            Assert.Throws<SelectedStorageInputCleanupException>(() => failures.ThrowIfFailed()); Assert.Same(first, work.FirstFailure);
            Assert.Equal(1, owner.Closes); Assert.Equal(1, stream.AsyncCloses);
        }

        [AvaloniaTheory]
        [InlineData("media")] [InlineData("caption")] [InlineData("guardian")] [InlineData("assistant")] [InlineData("proof")]
        public async Task ActualConnectedReturnedMediaRemainsKnownWhenSelectedReleaseFails(string consumer)
        {
            var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
            using var review = new ActionReviewViewModel(session); var events = new List<string>(); var cleanup = new IOException("selected owner release");
            var stream = new Workspace.SelectedStorageInputLifetimeTests.InputStream(events);
            var owner = new Workspace.SelectedStorageInputLifetimeTests.InputOwner(events) { Failure = cleanup };
            var files = new Workspace.SelectedStorageInputLifetimeTests.InputFiles(new(consumer == "caption" ? "private.vtt" : "private.png", "application/octet-stream", stream, owner));
            var media = new MediaDto { Id = Guid.NewGuid(), Revision = 7, ContentType = "video/mp4" };
            var caption = new CaptionDto("en", "human", "https://gateway.example/caption", null) { Id = Guid.NewGuid(), SourceRevision = 7 };
            var uploads = 0;
            gateway.Route = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/status", StringComparison.Ordinal)) return Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto));
                if (path.EndsWith("/captions", StringComparison.Ordinal)) { uploads++; return Task.FromResult(PresentationJson(caption, PlatformJsonContext.Default.CaptionDto)); }
                if (path.EndsWith("/media", StringComparison.Ordinal)) { uploads++; return Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto)); }
                return null;
            };
            using var vm = SelectedConsumer(consumer, session, review, files);
            await ReviewUploadForFixtureAsync(vm,gateway);
            if (vm is DocumentsViewModel captionEditor && consumer == "caption") { captionEditor.UploadedMedia.Add(media); captionEditor.CaptionMedia = media; }
            var publicFailure = await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(() => SelectedCommand(consumer, vm)); var work = SelectedWork(vm)!;
            Assert.Same(work.OutcomeFailure, publicFailure);
            Assert.Equal(1, uploads); Assert.True(work.BodyTask!.IsCompletedSuccessfully); Assert.Same(cleanup, Assert.Single(work.CleanupFailures));
            if (consumer == "caption") Assert.Same(await Assert.IsAssignableFrom<Task<CaptionDto>>(work.RequestTask), work.ActualReturnedValue);
            else Assert.Same(await Assert.IsAssignableFrom<Task<MediaDto>>(work.RequestTask), work.ActualReturnedValue);
            switch (vm)
            {
                case DocumentsViewModel content when consumer == "caption": Assert.Equal(caption.Id, Assert.Single(content.CaptionMedia!.Captions).Id); break;
                case DocumentsViewModel content: Assert.Equal(media.Id, Assert.Single(content.UploadedMedia).Id); break;
                case PeopleViewModel people: Assert.Equal(media.Id, people.EvidenceMedia!.Id); break;
                case ConnectedAssistantViewModel assistant: Assert.Equal(media.Id, Assert.Single(assistant.Attachments).Id); break;
                case DiscoveryViewModel market: Assert.Equal(media.Id, market.UploadedProof!.Id); break;
            }
            var failures = new PresentationCleanup(); await vm.BeginStop(failures);
            Assert.Throws<SelectedStorageInputCleanupException>(() => failures.ThrowIfFailed()); Assert.Equal(1, uploads); Assert.Equal(1, owner.Closes);
        }

        [AvaloniaFact]
        public async Task ActualCaptionReadFirstAndOriginalInputStayAheadOfCleanup()
        {
            var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
            using var review = new ActionReviewViewModel(session); var first = new IOException("selected caption read"); var cleanup = new IOException("caption stream close");
            var events = new List<string>(); var stream = new CaptionReadFailureStream(first, cleanup, events);
            var files = new Workspace.SelectedStorageInputLifetimeTests.InputFiles(new("private.vtt", "text/vtt", stream));
            using var vm = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "caption-lifetime.json")), files, new NoPlayback(), ["news"]);
            var original = new MediaDto { Id = Guid.NewGuid(), Revision = 7, ContentType = "video/mp4" }; vm.UploadedMedia.Add(original); vm.CaptionMedia = original; vm.CaptionDisclosureAccepted=true;
            await vm.UploadCaptionCommand.ExecuteAsync(null); var work = vm.SelectedInputWork!;
            Assert.Same(first, work.FirstFailure); Assert.Same(cleanup, Assert.Single(work.CleanupFailures)); Assert.Same(original, vm.CaptionMedia);
            Assert.Empty(original.Captions); Assert.Equal(1, stream.Reads); Assert.Equal(1, stream.Closes); Assert.Equal(1, gateway.AccountRequests);
        }

        [AvaloniaFact]
        public async Task ActualProofOwnerDrainWaitsOriginalCloseAndRetainsBorrowedPublicationFirst()
        {
            var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
            using var review = new ActionReviewViewModel(session); var events = new List<string>();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = new InvalidOperationException("borrowed proof observer"); var cleanup = new IOException("selected proof stream");
            var stream = new Workspace.SelectedStorageInputLifetimeTests.InputStream(events) { CloseTask = release.Task, OnClose = () => entered.TrySetResult() };
            var owner = new Workspace.SelectedStorageInputLifetimeTests.InputOwner(events);
            var files = new Workspace.SelectedStorageInputLifetimeTests.InputFiles(new("proof.png", "image/png", stream, owner));
            var media = new MediaDto { Id = Guid.NewGuid(), Revision = 7 }; var uploads = 0;
            gateway.Route = (request, _) => { if (request.RequestUri!.AbsolutePath.EndsWith("/media", StringComparison.Ordinal)) { uploads++; return Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto)); } return null; };
            using var vm = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "proof-lifetime.json")), true, files); vm.NewDraft();
            await ReviewUploadForFixtureAsync(vm,gateway);
            vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(vm.UploadedProof)) throw first; };
            var command = vm.UploadProofCommand.ExecuteAsync(null); await entered.Task;
            var work = vm.SelectedInputWork!; Assert.Same(first, work.FirstFailure); Assert.Equal(media.Id, vm.UploadedProof!.Id);
            var failures = new PresentationCleanup(); var stop = vm.BeginStop(failures);
            Assert.False(command.IsCompleted); Assert.False(stop.IsCompleted); Assert.Equal(0, owner.Closes);
            release.SetException(cleanup); var publicFailure = await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(() => command); await stop;
            Assert.Same(work.OutcomeFailure, publicFailure);
            Assert.Same(first, work.FirstFailure); Assert.Same(cleanup, Assert.Single(work.CleanupFailures));
            Assert.Throws<SelectedStorageInputCleanupException>(() => failures.ThrowIfFailed()); Assert.Equal(1, uploads); Assert.Equal(1, owner.Closes);
        }

        [AvaloniaFact]
        public async Task ActualPendingProofCloseSurvivesProfileSwitchAndRefusesASecondPicker()
        {
            var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
            using var review = new ActionReviewViewModel(session); var events = new List<string>(); var cleanup = new IOException("original pending proof release");
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stream = new Workspace.SelectedStorageInputLifetimeTests.InputStream(events) { CloseTask = release.Task, OnClose = () => entered.TrySetResult() };
            var owner = new Workspace.SelectedStorageInputLifetimeTests.InputOwner(events);
            var files = new Workspace.SelectedStorageInputLifetimeTests.InputFiles(new("original.png", "image/png", stream, owner));
            var media = new MediaDto { Id = Guid.NewGuid(), Revision = 7 }; var uploads = 0;
            gateway.Route = (request, _) => { if (request.RequestUri!.AbsolutePath.EndsWith("/media", StringComparison.Ordinal)) { uploads++; return Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto)); } return null; };
            using var vm = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "pending-profile-proof.json")), true, files); vm.NewDraft();
            await ReviewUploadForFixtureAsync(vm,gateway);
            var original = vm.UploadProofCommand.ExecuteAsync(null); await entered.Task; var work = vm.SelectedInputWork!;
            Assert.False(work.UseTask!.IsCompleted); Assert.Same(await Assert.IsAssignableFrom<Task<MediaDto>>(work.RequestTask), work.ActualReturnedValue);
            session.ProfileChoice = session.Profiles[1]; Assert.False(vm.IsBusy); vm.NewDraft(); vm.Name = "New profile's unfinished listing";
            Assert.Null(vm.UploadedProof); await vm.UploadProofCommand.ExecuteAsync(null);
            Assert.Same(work, vm.SelectedInputWork); Assert.Equal(1, files.Picks); Assert.Equal(1, uploads); Assert.Equal(0, owner.Closes);
            var failures = new PresentationCleanup(); var stop = vm.BeginStop(failures); Assert.False(stop.IsCompleted);
            release.SetException(cleanup); var publicFailure = await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(() => original); await stop;
            Assert.Same(work.OutcomeFailure, publicFailure);
            Assert.Same(work, vm.SelectedInputWork); Assert.Same(cleanup, work.FirstFailure); Assert.Same(cleanup, Assert.Single(work.CleanupFailures));
            Assert.Equal("New profile's unfinished listing", vm.Name); Assert.Null(vm.UploadedProof);
            Assert.Throws<SelectedStorageInputCleanupException>(() => failures.ThrowIfFailed()); Assert.Equal(1, stream.AsyncCloses); Assert.Equal(1, owner.Closes);
        }

        [AvaloniaFact]
        public async Task ActualReentrantProfilePickerRefusesUnreturnedOriginalUseAndAllowsAFreshExplicitSiblingAfterCleanSettlement()
        {
            var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
            using var review = new ActionReviewViewModel(session); var events = new List<string>();
            var stream = new Workspace.SelectedStorageInputLifetimeTests.InputStream(events); var owner = new Workspace.SelectedStorageInputLifetimeTests.InputOwner(events);
            var files = new Workspace.SelectedStorageInputLifetimeTests.InputFiles(new("original.png", "image/png", stream, owner));
            var media = new MediaDto { Id = Guid.NewGuid(), Revision = 7 }; var uploads = 0; Task? reentrant = null; SelectedStorageInputUse? originalWork = null;
            gateway.Route = (request, _) => { if (request.RequestUri!.AbsolutePath.EndsWith("/media", StringComparison.Ordinal)) { uploads++; return Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto)); } return null; };
            using var vm = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "reentrant-proof-picker.json")), true, files); vm.NewDraft();
            await ReviewUploadForFixtureAsync(vm,gateway);
            files.OnPick = () =>
            {
                originalWork = vm.SelectedInputWork; Assert.NotNull(originalWork); Assert.Null(originalWork.UseTask);
                session.ProfileChoice = session.Profiles[1]; vm.NewDraft(); vm.Name = "New profile input";
                reentrant = vm.UploadProofCommand.ExecuteAsync(null);
                Assert.Same(originalWork, vm.SelectedInputWork); Assert.Equal(1, files.Picks);
            };
            await vm.UploadProofCommand.ExecuteAsync(null); await Assert.IsAssignableFrom<Task>(reentrant);
            Assert.Same(originalWork, vm.SelectedInputWork); Assert.Equal(1, files.Picks); Assert.Equal(0, uploads);
            Assert.True(originalWork!.UseTask!.IsCompleted); Assert.True(originalWork.CloseReturned); Assert.False(originalWork.HasUnknownCleanup);
            Assert.IsAssignableFrom<OperationCanceledException>(originalWork.FirstFailure); Assert.Equal(1, stream.AsyncCloses); Assert.Equal(1, owner.Closes);
            Assert.Equal("New profile input", vm.Name);
            await ReviewUploadForFixtureAsync(vm,gateway);
            files.OnPick = null; files.Selected = new("fresh.png", "image/png", new Workspace.SelectedStorageInputLifetimeTests.InputStream(events), new Workspace.SelectedStorageInputLifetimeTests.InputOwner(events));
            await vm.UploadProofCommand.ExecuteAsync(null);
            Assert.NotSame(originalWork, vm.SelectedInputWork); Assert.Equal(2, files.Picks); Assert.Equal(1, uploads); Assert.Equal(media.Id, vm.UploadedProof!.Id);
            Assert.True(vm.SelectedInputWork!.BodyTask!.IsCompletedSuccessfully); Assert.True(vm.SelectedInputWork.CloseReturned);
        }

        private ConnectedFeatureViewModel SelectedConsumer(string consumer, CloudSessionViewModel session, ActionReviewViewModel review, ILocalAttachmentFiles files)
        {
            var locale = new AppLocaleService(Path.Combine(_directory, consumer + "-selected-input.json"));
            switch (consumer)
            {
                case "media": return new DocumentsViewModel(session, review, locale, files, new NoPlayback(), ["news"]);
                case "caption": return new DocumentsViewModel(session, review, locale, files, new NoPlayback(), ["news"]) { CaptionMedia = new() { Id = Guid.NewGuid(), Revision = 7, ContentType = "video/mp4" } };
                case "guardian": return new PeopleViewModel(session, files);
                case "assistant": return new ConnectedAssistantViewModel(session, review, locale, files) { Provider = new() { Id = "test", Available = true, SupportsImages = true, Recipients = new(1, new string('a', 64), "https://model.invalid", null, false, false) } };
                default: var market = new DiscoveryViewModel(session, review, locale, true, files); market.NewDraft(); return market;
            }
        }
        private static Task SelectedCommand(string consumer, ConnectedFeatureViewModel vm) => consumer switch
        {
            "media" => ((DocumentsViewModel)vm).UploadMediaCommand.ExecuteAsync(null),
            "caption" => ((DocumentsViewModel)vm).UploadCaptionCommand.ExecuteAsync(null),
            "guardian" => ((PeopleViewModel)vm).ChooseEvidenceCommand.ExecuteAsync(null),
            "assistant" => ((ConnectedAssistantViewModel)vm).AddImageCommand.ExecuteAsync(null),
            _ => ((DiscoveryViewModel)vm).UploadProofCommand.ExecuteAsync(null)
        };
        private static SelectedStorageInputUse? SelectedWork(ConnectedFeatureViewModel vm) => vm switch
        {
            DocumentsViewModel content => content.SelectedInputWork, PeopleViewModel people => people.SelectedInputWork,
            ConnectedAssistantViewModel assistant => assistant.SelectedInputWork, DiscoveryViewModel market => market.SelectedInputWork, _ => null
        };
        private sealed class CaptionReadFailureStream(Exception first, Exception cleanup, List<string> events) : MemoryStream
        {
            internal int Reads { get; private set; }
            internal int Closes { get; private set; }
            public override ValueTask<int> ReadAsync(Memory<byte> output, CancellationToken ct = default) { Reads++; events.Add("read"); throw first; }
            public override ValueTask DisposeAsync() { Closes++; events.Add("stream"); throw cleanup; }
        }
    }
}
