// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Avalonia.Platform.Storage;

namespace Aquavelle.UI.Tests.Features.Workspace;

/// <summary>Attachment source and local staged-save cases; native picker and power-loss behavior remain separate.</summary>
public sealed class LocalAttachmentExportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-attachment-export-" + Guid.NewGuid().ToString("N"));
    private static readonly byte[] Previous = [1, 2, 3, 4, 5];
    private static readonly byte[] Completed = [0, 128, 255, 20, 21, 22, 23, 24];
    private static readonly LocalAttachmentDto Attachment = new(Guid.NewGuid(), Guid.NewGuid(), "selected.bin", "application/octet-stream", Completed.Length, DateTime.UtcNow);

    [Fact]
    public async Task MissingOrFailedSourceNeverChoosesOrWritesADestination()
    {
        var files = new AttachmentFiles();
        var service = new Workspace { CopyFailure = new IOException("Original attachment is unavailable") };
        using var workspace = ViewModel(service, files);
        await workspace.ExportAttachmentCommand.ExecuteAsync(null);
        Assert.Equal(1, service.Copies); Assert.Equal(Attachment.Id, service.CopiedId);
        Assert.Equal(0, files.Saves); Assert.Null(files.Bytes);
        Assert.Equal(AppText.Get("ui.this.local.operation.could.not.finish.try.again.refreshing.will"), workspace.Message);
        Assert.Same(service.CopyFailure, OperationFailure(workspace));
    }

    [Fact]
    public async Task CancellationDuringSourcePreparationNeverOpensPickerOrChangesStoppedPresentation()
    {
        var files = new AttachmentFiles(); var service = new Workspace();
        using var workspace = ViewModel(service, files); var originalMessage = workspace.Message;
        service.AfterCopy = workspace.Dispose;
        await workspace.ExportAttachmentCommand.ExecuteAsync(null);
        Assert.Equal(1, service.Copies); Assert.Equal(0, files.Saves); Assert.Null(files.Bytes);
        Assert.Equal(originalMessage, workspace.Message); Assert.Null(OperationFailure(workspace));
    }

    [Fact]
    public async Task PreparedBytesAndExactFilenameReachPickerAndCancellationDiffersFromSavedOutcome()
    {
        var files = new AttachmentFiles { Saved = false }; var service = new Workspace();
        using var workspace = ViewModel(service, files);
        await workspace.ExportAttachmentCommand.ExecuteAsync(null);
        Assert.Equal(Completed, files.Bytes); Assert.Equal(Attachment.FileName, files.FileName);
        Assert.Equal(AppText.Get("ui.export.cancelled"), workspace.Message);
        files.Saved = true; await workspace.ExportAttachmentCommand.ExecuteAsync(null);
        Assert.Equal(Completed, files.Bytes); Assert.Equal(2, files.Saves); Assert.Equal(2, service.Copies);
        Assert.Equal(AppText.Get("ui.attachment.saved.to.your.chosen.destination"), workspace.Message);
    }

    [Fact]
    public async Task FailedSaveNeverReportsSavedAndCommittedCleanupFailureRetainsBothDiagnostics()
    {
        var files = new AttachmentFiles { SaveFailure = new IOException("Destination unavailable") };
        using var workspace = ViewModel(new Workspace(), files);
        await workspace.ExportAttachmentCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.this.local.operation.could.not.finish.try.again.refreshing.will"), workspace.Message);
        Assert.Same(files.SaveFailure, OperationFailure(workspace));
        var cleanup = new IOException("Selected handle release failure");
        var diagnostic = new InvalidOperationException("Diagnostic observer failure");
        var committedFiles = new AttachmentFiles { CleanupFailure = cleanup };
        using var committed = ViewModel(new Workspace(), committedFiles);
        typeof(LocalWorkspaceViewModel).GetProperty("OperationDiagnostic", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(committed, (Action<Exception>)(_ => throw diagnostic));
        await committed.ExportAttachmentCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.attachment.export.saved.cleanup.warning"), committed.Message);
        Assert.Equal(Completed, committedFiles.Bytes); Assert.Equal(1, committedFiles.Saves);
        var failure = Assert.IsType<AggregateException>(OperationFailure(committed));
        Assert.Equal(2, failure.InnerExceptions.Count); Assert.Same(cleanup, failure.InnerExceptions[0]); Assert.Same(diagnostic, failure.InnerExceptions[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommittedSaveAfterStopOrDisposalRetainsSavedBytesWithoutPublishingStaleUi(bool dispose)
    {
        var cleanup = new IOException("Committed handle cleanup failure");
        var files = new AttachmentFiles { CleanupFailure = cleanup }; using var workspace = ViewModel(new Workspace(), files);
        var originalMessage = workspace.Message;
        files.AfterSave = () =>
        {
            if (dispose) workspace.Dispose();
            else typeof(LocalWorkspaceViewModel).GetMethod("SealInteractiveAdmission", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
        };
        await workspace.ExportAttachmentCommand.ExecuteAsync(null);
        Assert.Equal(1, files.Saves); Assert.Equal(Completed, files.Bytes);
        Assert.Equal(originalMessage, workspace.Message); Assert.Same(cleanup, OperationFailure(workspace));
        await workspace.ExportAttachmentCommand.ExecuteAsync(null); Assert.Equal(1, files.Saves);
    }

    [Fact]
    public async Task PartialStagedCopyFailurePreservesExistingAttachmentAndRemovesOnlyItsStage()
    {
        var (destination, file, picker, files) = LocalDestination();
        using var source = new ObservedSource(Completed)
        { AfterFirstRead = () => Assert.Equal(Previous, File.ReadAllBytes(destination)), NextReadFailure = new IOException("Interrupted attachment read") };
        var failure = await Assert.ThrowsAsync<IOException>(() => files.SaveAttachmentAsync(Attachment.FileName, source, TestContext.Current.CancellationToken));
        Assert.Equal("Interrupted attachment read", failure.Message); Assert.Equal(Previous, File.ReadAllBytes(destination));
        Assert.Equal(new[] { destination }, Directory.GetFiles(_directory)); Assert.Equal(Attachment.FileName, picker.SuggestedName);
        Assert.Equal(0, file.WriteOpens); Assert.Equal(1, file.Disposals); Assert.True(source.CanRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringCopyOrBeforeCommitPreservesExistingBytes(bool cancelAtEnd)
    {
        var (destination, file, _, files) = LocalDestination(); using var cancellation = new CancellationTokenSource();
        using var source = new ObservedSource(Completed)
        { AfterFirstRead = cancelAtEnd ? null : cancellation.Cancel, EndOfSource = cancelAtEnd ? cancellation.Cancel : null };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.SaveAttachmentAsync(Attachment.FileName, source, cancellation.Token));
        Assert.Equal(Previous, File.ReadAllBytes(destination)); Assert.Equal(new[] { destination }, Directory.GetFiles(_directory));
        Assert.Equal(0, file.WriteOpens); Assert.Equal(1, file.Disposals);
    }

    [Fact]
    public async Task CompleteCommitReplacesExistingBytesAndLateCancellationKeepsSavedOutcome()
    {
        var (destination, file, _, files) = LocalDestination(); using var cancellation = new CancellationTokenSource();
        file.OnDispose = cancellation.Cancel;
        using var source = new ObservedSource(Completed) { AfterFirstRead = () => Assert.Equal(Previous, File.ReadAllBytes(destination)) };
        var result = await files.SaveAttachmentAsync(Attachment.FileName, source, cancellation.Token);
        Assert.True(result.Saved); Assert.Null(result.CleanupFailure); Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(Completed, File.ReadAllBytes(destination)); Assert.Equal(new[] { destination }, Directory.GetFiles(_directory));
        Assert.Equal(0, file.WriteOpens); Assert.Equal(1, file.Disposals); Assert.True(source.CanRead);
    }

    [Fact]
    public async Task NewDestinationAppearsOnlyAfterTheCompleteCopy()
    {
        Directory.CreateDirectory(_directory); var destination = Path.Combine(_directory, Attachment.FileName);
        var file = new SelectedFile(new Uri(destination)); var files = new WorkspaceArchiveFiles(() => new Picker(file.AsStorageFile()).AsStorageProvider());
        using var source = new ObservedSource(Completed) { AfterFirstRead = () => Assert.False(File.Exists(destination)) };
        Assert.True((await files.SaveAttachmentAsync(Attachment.FileName, source, TestContext.Current.CancellationToken)).Saved);
        Assert.Equal(Completed, File.ReadAllBytes(destination)); Assert.Equal(new[] { destination }, Directory.GetFiles(_directory)); Assert.Equal(0, file.WriteOpens);
    }

    [Theory]
    [InlineData("content://documents/existing.bin")]
    [InlineData("https://cloud.example/existing.bin")]
    public async Task UnsupportedProviderNeverOpensWritableStreamOrReadsCompletedContent(string uri)
    {
        var file = new SelectedFile(new Uri(uri)); var files = new WorkspaceArchiveFiles(() => new Picker(file.AsStorageFile()).AsStorageProvider());
        using var source = new ObservedSource(Completed);
        await Assert.ThrowsAsync<NotSupportedException>(() => files.SaveAttachmentAsync(Attachment.FileName, source, TestContext.Current.CancellationToken));
        Assert.Equal(0, source.Reads); Assert.Equal(0, file.WriteOpens); Assert.Equal(1, file.Disposals); Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task RealUnsupportedDestinationMessageAndOriginalCleanupFailureReachViewModelWithoutSavedClaim()
    {
        var cleanup = new IOException("Selected unsupported handle release failure");
        var file = new SelectedFile(new Uri("content://documents/existing.bin"));
        var files = new WorkspaceArchiveFiles(() => new Picker(file.AsStorageFile()).AsStorageProvider()); var service = new Workspace();
        using var workspace = ViewModel(service, files);
        await workspace.ExportAttachmentCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.attachment.export.requires.local.atomic.destination"), workspace.Message);
        Assert.IsType<NotSupportedException>(OperationFailure(workspace));
        Assert.Equal(1, service.Copies); Assert.Equal(0, file.WriteOpens); Assert.Equal(1, file.Disposals);

        var failedFile = new SelectedFile(new Uri("content://documents/existing.bin")) { OnDispose = () => throw cleanup };
        var failedFiles = new WorkspaceArchiveFiles(() => new Picker(failedFile.AsStorageFile()).AsStorageProvider());
        using var failedCleanup = ViewModel(new Workspace(), failedFiles);
        await failedCleanup.ExportAttachmentCommand.ExecuteAsync(null);
        var failure = Assert.IsType<AggregateException>(OperationFailure(failedCleanup));
        var unsupported = Assert.IsType<NotSupportedException>(failure.InnerExceptions[0]);
        Assert.Equal(AppText.Get("ui.attachment.export.requires.local.atomic.destination"), unsupported.Message);
        Assert.Same(cleanup, failure.InnerExceptions[1]); Assert.Equal(2, failure.InnerExceptions.Count);
        Assert.Equal(AppText.Get("ui.this.local.operation.could.not.finish.try.again.refreshing.will"), failedCleanup.Message);
        Assert.Equal(0, failedFile.WriteOpens); Assert.Equal(1, failedFile.Disposals); Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task CancelledPickerDoesNotReadOrDisposeCompletedContent()
    {
        var files = new WorkspaceArchiveFiles(() => new Picker(null).AsStorageProvider()); using var source = new ObservedSource(Completed);
        Assert.False((await files.SaveAttachmentAsync(Attachment.FileName, source, TestContext.Current.CancellationToken)).Saved);
        Assert.Equal(0, source.Reads); Assert.True(source.CanRead); Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task CopyFailureAndSelectedHandleFailurePreserveBothOriginalErrorsAndOldBytes()
    {
        var (destination, file, _, files) = LocalDestination();
        var original = new IOException("Original copy failure"); var cleanup = new IOException("Selected handle release failure");
        file.OnDispose = () => throw cleanup; using var source = new ObservedSource(Completed) { NextReadFailure = original };
        var failure = await Assert.ThrowsAsync<AggregateException>(() => files.SaveAttachmentAsync(Attachment.FileName, source, TestContext.Current.CancellationToken));
        Assert.Equal(2, failure.InnerExceptions.Count); Assert.Same(original, failure.InnerExceptions[0]); Assert.Same(cleanup, failure.InnerExceptions[1]);
        Assert.Equal(Previous, File.ReadAllBytes(destination)); Assert.Equal(new[] { destination }, Directory.GetFiles(_directory)); Assert.Equal(1, file.Disposals);
    }

    [Fact]
    public async Task CommittedAttachmentAndSelectedHandleFailureReturnDistinctSavedAndCleanupOutcomes()
    {
        var (destination, file, _, files) = LocalDestination(); var cleanup = new IOException("Selected handle release failure");
        file.OnDispose = () => throw cleanup; using var source = new ObservedSource(Completed);
        var result = await files.SaveAttachmentAsync(Attachment.FileName, source, TestContext.Current.CancellationToken);
        Assert.True(result.Saved); Assert.Same(cleanup, result.CleanupFailure);
        Assert.Equal(Completed, File.ReadAllBytes(destination)); Assert.Equal(new[] { destination }, Directory.GetFiles(_directory)); Assert.Equal(0, file.WriteOpens);
    }

    private static LocalWorkspaceViewModel ViewModel(Workspace service, ILocalAttachmentFiles files) => new(service, files) { AttachmentChoice = Attachment };
    private static Exception? OperationFailure(LocalWorkspaceViewModel workspace) => (Exception?)typeof(LocalWorkspaceViewModel)
        .GetProperty("OperationFailure", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(workspace);
    private (string Destination, SelectedFile File, Picker Picker, WorkspaceArchiveFiles Files) LocalDestination()
    {
        Directory.CreateDirectory(_directory); var destination = Path.Combine(_directory, Attachment.FileName);
        File.WriteAllBytes(destination, Previous); var file = new SelectedFile(new Uri(destination)); var picker = new Picker(file.AsStorageFile());
        return (destination, file, picker, new WorkspaceArchiveFiles(() => picker.AsStorageProvider()));
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }

    private sealed class SelectedFile(Uri path)
    {
        public IStorageFile AsStorageFile() => StorageTestProxy.Wrap<IStorageFile>(this);
        public string Name => Attachment.FileName; public Uri Path => path; public bool CanBookmark => false;
        public int WriteOpens { get; private set; } public int Disposals { get; private set; } public Action? OnDispose { get; set; }
        public Task<Stream> OpenWriteAsync() { WriteOpens++; throw new InvalidOperationException("Must not truncate an old attachment"); }
        public Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
        public void Dispose() { Disposals++; OnDispose?.Invoke(); }
    }
    private sealed class Picker(IStorageFile? file)
    {
        public IStorageProvider AsStorageProvider() => StorageTestProxy.Wrap<IStorageProvider>(this);
        public string? SuggestedName { get; private set; }
        public bool CanSave => true; public bool CanOpen => false; public bool CanPickFolder => false;
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) { SuggestedName = options.SuggestedFileName; return Task.FromResult(file); }
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri path) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri path) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder folder) => throw new NotSupportedException();
    }
    private sealed class ObservedSource(byte[] bytes) : Stream
    {
        private int _position; private bool _disposed;
        public int Reads { get; private set; } public Action? AfterFirstRead { get; init; } public Action? EndOfSource { get; init; }
        public Exception? NextReadFailure { get; init; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); Reads++;
            if (Reads > 1 && NextReadFailure is not null) throw NextReadFailure;
            var count = Math.Min(Math.Min(4, buffer.Length), bytes.Length - _position);
            bytes.AsMemory(_position, count).CopyTo(buffer); _position += count;
            if (Reads == 1) AfterFirstRead?.Invoke(); if (count == 0) EndOfSource?.Invoke(); return ValueTask.FromResult(count);
        }
        protected override void Dispose(bool disposing) { _disposed = true; base.Dispose(disposing); }
        public override bool CanRead => !_disposed; public override bool CanWrite => false; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    private sealed class AttachmentFiles : ILocalAttachmentFiles
    {
        public bool Saved { get; set; } = true; public Exception? CleanupFailure { get; set; } public Exception? SaveFailure { get; set; }
        public int Saves { get; private set; } public byte[]? Bytes { get; private set; } public string? FileName { get; private set; }
        public Action? AfterSave { get; set; }
        public async Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default)
        {
            Saves++; FileName = fileName; using var saved = new MemoryStream(); await completedContent.CopyToAsync(saved, ct); Bytes = saved.ToArray();
            if (SaveFailure is not null) throw SaveFailure; AfterSave?.Invoke(); return new(Saved, CleanupFailure);
        }
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class Workspace : ILocalWorkspaceService
    {
        public int Copies { get; private set; } public Guid? CopiedId { get; private set; } public Exception? CopyFailure { get; init; } public Action? AfterCopy { get; set; }
        public async Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default)
        {
            Copies++; CopiedId = attachmentId; await destination.WriteAsync(Completed, ct);
            if (CopyFailure is not null) throw CopyFailure; AfterCopy?.Invoke();
        }
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
