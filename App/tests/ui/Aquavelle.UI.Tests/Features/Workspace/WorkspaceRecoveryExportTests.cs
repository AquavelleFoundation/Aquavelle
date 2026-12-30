// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Avalonia.Platform.Storage;

namespace Aquavelle.UI.Tests.Features.Workspace;

/// <summary>Local staged-save source cases; native picker, cloud and power-loss behavior require separate observation.</summary>
public sealed class WorkspaceRecoveryExportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-archive-export-" + Guid.NewGuid().ToString("N"));
    private static readonly byte[] PreviousArchive = [1, 2, 3, 4, 5];
    private static readonly byte[] CompletedArchive = [20, 21, 22, 23, 24, 25, 26, 27];

    [Fact]
    public async Task PartialCopyFailurePreservesExistingArchiveAndRemovesOnlyItsStage()
    {
        var (destination, file, files) = LocalDestination();
        using var source = new ObservedSource(CompletedArchive)
        {
            AfterFirstRead = () => Assert.Equal(PreviousArchive, File.ReadAllBytes(destination)),
            NextReadFailure = new IOException("Interrupted archive read")
        };
        var failure = await Assert.ThrowsAsync<IOException>(() => files.SaveExportAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal("Interrupted archive read", failure.Message);
        Assert.Equal(PreviousArchive, File.ReadAllBytes(destination));
        Assert.Equal(new[] { destination }, Directory.GetFiles(_directory));
        Assert.Equal(0, file.WriteOpens); Assert.Equal(1, file.Disposals); Assert.True(source.CanRead);
    }

    [Fact]
    public async Task CancellationDuringCopyPreservesExistingArchiveAndClosesSelectedHandle()
    {
        var (destination, file, files) = LocalDestination(); using var cancellation = new CancellationTokenSource();
        using var source = new ObservedSource(CompletedArchive) { AfterFirstRead = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.SaveExportAsync(source, cancellation.Token));
        Assert.Equal(PreviousArchive, File.ReadAllBytes(destination));
        Assert.Equal(new[] { destination }, Directory.GetFiles(_directory));
        Assert.Equal(0, file.WriteOpens); Assert.Equal(1, file.Disposals);
    }

    [Fact]
    public async Task CancellationAfterFinalSourceReadStillPreventsCommit()
    {
        var (destination, file, files) = LocalDestination(); using var cancellation = new CancellationTokenSource();
        using var source = new ObservedSource(CompletedArchive) { EndOfSource = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.SaveExportAsync(source, cancellation.Token));
        Assert.Equal(PreviousArchive, File.ReadAllBytes(destination));
        Assert.Equal(new[] { destination }, Directory.GetFiles(_directory)); Assert.Equal(1, file.Disposals);
    }

    [Fact]
    public async Task SuccessfulCommitReplacesWholeArchiveAndLaterCancellationDoesNotReverseSuccess()
    {
        var (destination, file, files) = LocalDestination(); using var cancellation = new CancellationTokenSource();
        file.OnDispose = cancellation.Cancel;
        using var source = new ObservedSource(CompletedArchive)
        { AfterFirstRead = () => Assert.Equal(PreviousArchive, File.ReadAllBytes(destination)) };
        Assert.True((await files.SaveExportAsync(source, cancellation.Token)).Saved);
        Assert.Equal(CompletedArchive, File.ReadAllBytes(destination)); Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(new[] { destination }, Directory.GetFiles(_directory));
        Assert.Equal(0, file.WriteOpens); Assert.Equal(1, file.Disposals); Assert.True(source.CanRead);
    }

    [Fact]
    public async Task NewLocalDestinationAppearsOnlyAfterCompleteCopy()
    {
        Directory.CreateDirectory(_directory); var destination = Path.Combine(_directory, "new.aquavelle");
        var file = new SelectedFile(new Uri(destination)); var files = new WorkspaceArchiveFiles(() => new Picker(file.AsStorageFile()).AsStorageProvider());
        using var source = new ObservedSource(CompletedArchive) { AfterFirstRead = () => Assert.False(File.Exists(destination)) };
        Assert.True((await files.SaveExportAsync(source, TestContext.Current.CancellationToken)).Saved); Assert.Equal(CompletedArchive, File.ReadAllBytes(destination));
        Assert.Equal(new[] { destination }, Directory.GetFiles(_directory)); Assert.Equal(0, file.WriteOpens);
    }

    [Theory]
    [InlineData("content://documents/existing.aquavelle")]
    [InlineData("https://cloud.example/existing.aquavelle")]
    public async Task UnsupportedProviderNeverOpensWritableStreamOrReadsArchive(string uri)
    {
        var file = new SelectedFile(new Uri(uri)); var files = new WorkspaceArchiveFiles(() => new Picker(file.AsStorageFile()).AsStorageProvider());
        using var source = new ObservedSource(CompletedArchive);
        var failure = await Assert.ThrowsAsync<NotSupportedException>(() => files.SaveExportAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal(AppText.Get("ui.archive.export.requires.local.atomic.destination"), failure.Message);
        Assert.Equal(0, source.Reads); Assert.Equal(0, file.WriteOpens); Assert.Equal(1, file.Disposals);
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task CancelledPickerDoesNotReadOrDisposeTheCompletedArchive()
    {
        var files = new WorkspaceArchiveFiles(() => new Picker(null).AsStorageProvider()); using var source = new ObservedSource(CompletedArchive);
        Assert.False((await files.SaveExportAsync(source, TestContext.Current.CancellationToken)).Saved); Assert.Equal(0, source.Reads); Assert.True(source.CanRead);
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task InvalidEncryptionNeverChoosesDestinationAndFailedSaveNeverReportsExported()
    {
        var chosen = new ArchiveFiles(); var encryption = new Archives { Failure = new ArgumentException("Invalid recovery password") };
        using var rejected = new WorkspaceRecoveryViewModel(encryption, chosen) { Password = "invalid" };
        await rejected.ExportCommand.ExecuteAsync(null);
        Assert.Equal(0, chosen.Saves); Assert.Equal("Invalid recovery password", rejected.Message);

        chosen.Failure = new IOException("Destination unavailable");
        using var failed = new WorkspaceRecoveryViewModel(new Archives(), chosen) { Password = "a valid recovery password" };
        await failed.ExportCommand.ExecuteAsync(null);
        Assert.Equal(CompletedArchive, chosen.Bytes); Assert.Equal(1, chosen.Saves);
        Assert.Equal("a valid recovery password", failed.Password);
        Assert.Equal(AppText.Get("ui.recovery.could.not.finish.check.the.destination.file.or.refresh"), failed.Message);
    }

    [Fact]
    public async Task PickerCancellationAndCommittedSaveHaveDistinctRecoveryMessages()
    {
        var chosen = new ArchiveFiles { Commit = false };
        using var recovery = new WorkspaceRecoveryViewModel(new Archives(), chosen) { Password = "a valid recovery password" };
        await recovery.ExportCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.export.cancelled"), recovery.Message); Assert.NotEmpty(recovery.Password);
        chosen.Commit = true; await recovery.ExportCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.encrypted.workspace.exported.keep.the.file.and.its.password.safely"), recovery.Message);
        Assert.Empty(recovery.Password); Assert.Equal(CompletedArchive, chosen.Bytes); Assert.Equal(2, chosen.Saves);
    }

    [Fact]
    public async Task CopyAndSelectedHandleFailuresRetainBothOriginalErrorsWithoutReplacingArchive()
    {
        var (destination, file, files) = LocalDestination();
        var copyFailure = new IOException("Original copy failure"); var cleanupFailure = new IOException("Selected handle release failure");
        file.OnDispose = () => throw cleanupFailure;
        using var source = new ObservedSource(CompletedArchive) { NextReadFailure = copyFailure };
        var failure = await Assert.ThrowsAsync<AggregateException>(() => files.SaveExportAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal(2, failure.InnerExceptions.Count); Assert.Same(copyFailure, failure.InnerExceptions[0]); Assert.Same(cleanupFailure, failure.InnerExceptions[1]);
        Assert.Equal(PreviousArchive, File.ReadAllBytes(destination)); Assert.Equal(new[] { destination }, Directory.GetFiles(_directory));
        Assert.Equal(0, file.WriteOpens); Assert.Equal(1, file.Disposals);
    }

    [Fact]
    public async Task CommittedArchiveAndSelectedHandleFailureReturnSeparateSavedAndCleanupOutcomes()
    {
        var (destination, file, files) = LocalDestination(); var cleanupFailure = new IOException("Selected handle release failure");
        file.OnDispose = () => throw cleanupFailure; using var source = new ObservedSource(CompletedArchive);
        var result = await files.SaveExportAsync(source, TestContext.Current.CancellationToken);
        Assert.True(result.Saved); Assert.Same(cleanupFailure, result.CleanupFailure);
        Assert.Equal(CompletedArchive, File.ReadAllBytes(destination)); Assert.Equal(new[] { destination }, Directory.GetFiles(_directory));
        Assert.Equal(1, file.Disposals); Assert.Equal(0, file.WriteOpens);

        var chosen = new ArchiveFiles { CleanupFailure = cleanupFailure };
        using var recovery = new WorkspaceRecoveryViewModel(new Archives(), chosen) { Password = "a valid recovery password" };
        var diagnosticFailure = new InvalidOperationException("Cleanup diagnostic observer failed");
        typeof(WorkspaceRecoveryViewModel).GetProperty("OperationDiagnostic", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(recovery, (Action<Exception>)(_ => throw diagnosticFailure));
        await recovery.ExportCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.archive.export.saved.cleanup.warning"), recovery.Message); Assert.Empty(recovery.Password);
        Assert.Equal(1, chosen.Saves); Assert.Equal(CompletedArchive, chosen.Bytes);
        var recorded = Assert.IsType<AggregateException>(typeof(WorkspaceRecoveryViewModel)
            .GetProperty("OperationFailure", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(recovery));
        Assert.Equal(2, recorded.InnerExceptions.Count);
        Assert.Same(cleanupFailure, recorded.InnerExceptions[0]); Assert.Same(diagnosticFailure, recorded.InnerExceptions[1]);
    }

    [Theory]
    [InlineData(nameof(WorkspaceRecoveryViewModel.HasPreview))]
    [InlineData(nameof(WorkspaceRecoveryViewModel.Password))]
    public async Task CancelRestoreCommitsAllPrivateStateBeforeAttemptingEachChangedNotification(string throwingProperty)
    {
        var original = new RecoveryOperations();
        using var recovery = new WorkspaceRecoveryViewModel(original, original)
        { Password = "the original preview password", RestorePreferences = true };
        await recovery.PreviewCommand.ExecuteAsync(null);
        Assert.True(recovery.HasPreview); Assert.Empty(recovery.Password);
        var description = recovery.PreviewDescription;
        recovery.Password = "a new password typed while reviewing";
        var first = new InvalidOperationException("Recovery observer failed");
        var changed = new List<string>(); var changing = 0;
        System.ComponentModel.PropertyChangedEventHandler observer = (_, args) =>
        {
            if (args.PropertyName is not (nameof(WorkspaceRecoveryViewModel.HasPreview) or nameof(WorkspaceRecoveryViewModel.Password))) return;
            changed.Add(args.PropertyName!);
            Assert.False(recovery.HasPreview); Assert.Empty(recovery.Password);
            Assert.Null(typeof(WorkspaceRecoveryViewModel).GetField("_preview", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(recovery));
            if (args.PropertyName == throwingProperty) throw first;
        };
        System.ComponentModel.PropertyChangingEventHandler before = (_, args) =>
        {
            if (args.PropertyName is nameof(WorkspaceRecoveryViewModel.HasPreview) or nameof(WorkspaceRecoveryViewModel.Password))
            { changing++; throw new InvalidOperationException("Private clearing must commit before borrowed observers"); }
        };
        recovery.PropertyChanged += observer; recovery.PropertyChanging += before;
        try
        {
            Assert.Same(first, Assert.Throws<InvalidOperationException>(() => recovery.CancelRestoreCommand.Execute(null)));
            Assert.Equal(new[] { nameof(WorkspaceRecoveryViewModel.HasPreview), nameof(WorkspaceRecoveryViewModel.Password) }, changed);
            Assert.Equal(0, changing); Assert.False(recovery.HasPreview); Assert.Empty(recovery.Password);
            Assert.Equal(description, recovery.PreviewDescription); Assert.True(recovery.RestorePreferences);
            Assert.Equal(AppText.Get("ui.restore.cancelled.current.work.is.unchanged"), recovery.Message);
            await recovery.RestoreCommand.ExecuteAsync(null);
            recovery.CancelRestoreCommand.Execute(null);
            Assert.Equal(2, changed.Count); Assert.Equal(1, original.Picks); Assert.Equal(1, original.Previews);
            Assert.Equal(0, original.Restores); Assert.Equal(0, original.Exports); Assert.Equal(0, original.Saves);
        }
        finally { recovery.PropertyChanged -= observer; recovery.PropertyChanging -= before; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectDisposeAttemptsOriginalCancellationAndSourceDisposalAfterPasswordObserverFailure(bool failCancellation)
    {
        var original = new RecoveryOperations { HoldExport = true };
        var recovery = new WorkspaceRecoveryViewModel(original, original) { Password = "the pending export password" };
        var lifetime = (CancellationTokenSource)typeof(WorkspaceRecoveryViewModel)
            .GetField("_lifetime", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(recovery)!;
        var pending = recovery.ExportCommand.ExecuteAsync(null);
        System.ComponentModel.PropertyChangedEventHandler? observer = null;
        try
        {
            var token = await original.ExportStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var first = new InvalidOperationException("Password observer failed");
            var cancellationFailure = new IOException("Original cancellation callback failed");
            var cancellationCalls = 0; var notifications = 0;
            using var registration = token.Register(() =>
            {
                cancellationCalls++;
                Assert.Empty(recovery.Password); Assert.False(recovery.HasPreview);
                if (failCancellation) throw cancellationFailure;
            });
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(WorkspaceRecoveryViewModel.Password)) return;
                notifications++; Assert.Empty(recovery.Password); Assert.False(recovery.HasPreview);
                recovery.Dispose(); // Reentrant disposal must not replay any original cleanup.
                throw first;
            };
            recovery.PropertyChanged += observer;
            var observed = Record.Exception(recovery.Dispose);
            if (failCancellation)
            {
                var both = Assert.IsType<AggregateException>(observed);
                Assert.Equal(2, both.InnerExceptions.Count); Assert.Same(first, both.InnerExceptions[0]);
                var cancellation = Assert.IsType<AggregateException>(both.InnerExceptions[1]);
                Assert.Single(cancellation.InnerExceptions); Assert.Same(cancellationFailure, cancellation.InnerExceptions[0]);
            }
            else Assert.Same(first, observed);
            Assert.True(token.IsCancellationRequested);
            Assert.Throws<ObjectDisposedException>(() => { _ = lifetime.Token; });
            recovery.Dispose();
            Assert.Equal(1, notifications); Assert.Equal(1, cancellationCalls);
            Assert.Equal(1, original.Exports); Assert.Equal(0, original.Saves);
            Assert.False(pending.IsCompleted);
        }
        finally
        {
            if (observer is not null) recovery.PropertyChanged -= observer;
            original.ReleaseExport.TrySetResult(true);
            try { recovery.Dispose(); }
            finally { await pending; }
        }
        Assert.Equal(1, original.Exports); Assert.Equal(0, original.Saves);
        await recovery.ExportCommand.ExecuteAsync(null);
        Assert.Equal(1, original.Exports); Assert.Equal(0, original.Saves);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NullPasswordStillClearsAndCannotInterruptCancelOrDirectDispose(bool disposeDirectly)
    {
        var original = new RecoveryOperations();
        var recovery = new WorkspaceRecoveryViewModel(original, original);
        var lifetime = (CancellationTokenSource)typeof(WorkspaceRecoveryViewModel)
            .GetField("_lifetime", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(recovery)!;
        var token = lifetime.Token;
        recovery.Password = null!; // The generated public setter does not normalize runtime null input.
        var notifications = 0;
        System.ComponentModel.PropertyChangedEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(WorkspaceRecoveryViewModel.Password)) return;
            notifications++; Assert.Empty(recovery.Password); Assert.False(recovery.HasPreview);
        };
        recovery.PropertyChanged += observer;
        try
        {
            if (disposeDirectly) recovery.Dispose();
            else
            {
                recovery.CancelRestoreCommand.Execute(null);
                Assert.False(token.IsCancellationRequested); Assert.Equal(token, lifetime.Token);
                Assert.Equal(AppText.Get("ui.restore.cancelled.current.work.is.unchanged"), recovery.Message);
                recovery.Dispose();
            }
            Assert.Empty(recovery.Password); Assert.False(recovery.HasPreview); Assert.Equal(1, notifications);
            Assert.True(token.IsCancellationRequested);
            Assert.Throws<ObjectDisposedException>(() => { _ = lifetime.Token; });
            recovery.Dispose();
            Assert.Equal(1, notifications); Assert.Equal(0, original.Picks); Assert.Equal(0, original.Previews);
            Assert.Equal(0, original.Restores); Assert.Equal(0, original.Exports); Assert.Equal(0, original.Saves);
        }
        finally { recovery.PropertyChanged -= observer; recovery.Dispose(); }
    }

    private (string Destination, SelectedFile File, WorkspaceArchiveFiles Files) LocalDestination()
    {
        Directory.CreateDirectory(_directory); var destination = Path.Combine(_directory, "previous.aquavelle");
        File.WriteAllBytes(destination, PreviousArchive); var file = new SelectedFile(new Uri(destination));
        return (destination, file, new WorkspaceArchiveFiles(() => new Picker(file.AsStorageFile()).AsStorageProvider()));
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }

    private sealed class SelectedFile(Uri path)
    {
        public IStorageFile AsStorageFile() => StorageTestProxy.Wrap<IStorageFile>(this);
        public string Name => "workspace.aquavelle";
        public Uri Path => path;
        public bool CanBookmark => false;
        public int WriteOpens { get; private set; }
        public int Disposals { get; private set; }
        public Action? OnDispose { get; set; }
        public Task<Stream> OpenWriteAsync() { WriteOpens++; throw new InvalidOperationException("Must not open the previous archive for writing"); }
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
        public bool CanSave => true; public bool CanOpen => false; public bool CanPickFolder => false;
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) => Task.FromResult(file);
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
        private int _position;
        private bool _disposed;
        public int Reads { get; private set; }
        public Action? AfterFirstRead { get; init; }
        public Action? EndOfSource { get; init; }
        public Exception? NextReadFailure { get; init; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); Reads++;
            if (Reads > 1 && NextReadFailure is not null) throw NextReadFailure;
            var count = Math.Min(Math.Min(4, buffer.Length), bytes.Length - _position);
            bytes.AsMemory(_position, count).CopyTo(buffer); _position += count;
            if (Reads == 1) AfterFirstRead?.Invoke(); if (count == 0) EndOfSource?.Invoke();
            return ValueTask.FromResult(count);
        }
        protected override void Dispose(bool disposing) { _disposed = true; base.Dispose(disposing); }
        public override bool CanRead => !_disposed; public override bool CanWrite => false; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    private sealed class RecoveryOperations : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        public bool HoldExport { get; init; }
        public int Picks { get; private set; }
        public int Previews { get; private set; }
        public int Restores { get; private set; }
        public int Exports { get; private set; }
        public int Saves { get; private set; }
        public TaskCompletionSource<CancellationToken> ExportStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseExport { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task ExportAsync(Stream destination, string password, CancellationToken ct = default)
        {
            Exports++; ExportStarted.TrySetResult(ct);
            if (HoldExport) await ReleaseExport.Task;
            ct.ThrowIfCancellationRequested();
            await destination.WriteAsync(CompletedArchive, ct);
        }
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default)
        { Picks++; return Task.FromResult<Stream?>(new MemoryStream(CompletedArchive)); }
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default)
        {
            Previews++;
            var preferences = new AppProfileDto(Guid.NewGuid(), "Synthetic recovery", Aquavelle.Domain.Enums.Currency.USD, DateTime.UtcNow);
            return Task.FromResult(new WorkspaceRestorePreview(new WorkspaceArchive(1, DateTime.UtcNow, preferences, [], []), 0, 0));
        }
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default)
        { Restores++; return Task.FromResult(new WorkspaceRestoreResult(0, 0, 0, restorePreferences)); }
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default)
        { Saves++; return Task.FromResult(new WorkspaceArchiveExportResult(true)); }
    }
    private sealed class Archives : IWorkspaceArchiveService
    {
        public Exception? Failure { get; init; }
        public async Task ExportAsync(Stream destination, string password, CancellationToken ct = default)
        { if (Failure is not null) throw Failure; await destination.WriteAsync(CompletedArchive, ct); }
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class ArchiveFiles : IWorkspaceArchiveFiles
    {
        public bool Commit { get; set; } = true;
        public Exception? Failure { get; set; }
        public Exception? CleanupFailure { get; set; }
        public int Saves { get; private set; }
        public byte[]? Bytes { get; private set; }
        public async Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default)
        { Saves++; using var saved = new MemoryStream(); await encryptedArchive.CopyToAsync(saved, ct); Bytes = saved.ToArray(); if (Failure is not null) throw Failure; return new(Commit, CleanupFailure); }
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
