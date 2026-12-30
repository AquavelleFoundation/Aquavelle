// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Workspace;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Workspace;

// Maintained UI project; original product VM/file/helper paths, synthetic memory streams only. All new cases UNRUN.
public sealed class LocalProjectSnapshotInspectionTests
{
    internal static byte[] ProducerBytes()
    {
        var id = Guid.Parse("a719f07e-f414-4fbb-a82b-7a2a250a205a");
        var at = new DateTimeOffset(2026, 10, 23, 0, 0, 0, TimeSpan.Zero);
        return JsonSerializer.SerializeToUtf8Bytes(new ProjectExportSnapshotDto(ProjectSnapshotInspector.Format, 1,
            id, id, id, 4, at, at, new("حديقة", "", "Private notes", "Private plan", "en",
                [new(id, "Task", false)], [new(id, "Observation", null, "", "Private observation", at)],
                [new(id, 9, 3, "image.png", "image/png", 8, "quarantined")]),
            new(true, true, true, true, false, false, false, false)), PlatformJsonContext.Default.ProjectExportSnapshotDto);
    }
    [Fact]
    public async Task ActualRecoveryEntryUsesNoSessionPasswordArchiveOrSaveAndKeepsTheOriginalReadCloseTask()
    {
        var source = new Input(ProducerBytes()); var files = new Files(source); var archives = new NoArchive();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files) { Password = "unchanged local password" };
        var original = vm.InspectProjectSnapshotCommand.ExecuteAsync(null); await original;
        var work = Assert.IsType<Aquavelle.UI.Platform.SelectedStorageInputUse>(vm.SelectedInputWork);
        Assert.Same(original, vm.InspectProjectSnapshotCommand.ExecutionTask);
        Assert.True(work.ReadTask!.IsCompletedSuccessfully); Assert.True(work.UseTask!.IsCompletedSuccessfully);
        Assert.True(work.CloseAttempted); Assert.True(work.CloseReturned);
        Assert.Same(files.Selected, work.SelectedReceiver); Assert.Same(files.Selected!.CloseTask, work.OriginalClose!.Value.AsTask());
        Assert.Same(work.ActualReturnedValue, vm.SnapshotInspection); Assert.True(vm.HasSnapshotInspection);
        Assert.Equal("untrusted.aqv", vm.SnapshotInspectionFileName);
        Assert.NotEqual(vm.SnapshotInspectionFileName, vm.SnapshotInspection!.ClaimedProjectName);
        Assert.Equal(1, vm.SnapshotInspection!.TaskCount); Assert.Equal(1, vm.SnapshotInspection.AttachmentMetadataCount);
        Assert.Equal("unchanged local password", vm.Password); Assert.False(vm.HasPreview);
        Assert.False(vm.IsBusy); Assert.Equal(1, source.Closes); Assert.Equal(0, archives.Calls);
        Assert.Equal(0, files.Saves); Assert.Equal(1, files.Picks); Assert.True(source.EofObserved);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task NonseekableExactLimitRequiresActualEofAndPlusOneRefusesBeforeReport(bool extra)
    {
        var bytes = new byte[ProjectSnapshotInspector.MaximumUtf8Bytes + (extra ? 1 : 0)];
        Array.Fill(bytes, (byte)' '); ProducerBytes().CopyTo(bytes, 0);
        var source = new Input(bytes); var archives = new NoArchive(); var files = new Files(source);
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files);
        var original = vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
        if (extra)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => original);
            Assert.False(vm.HasSnapshotInspection); Assert.False(source.EofObserved);
        }
        else { await original; Assert.True(vm.HasSnapshotInspection); Assert.True(source.EofObserved); }
        Assert.Equal(1, source.Closes); Assert.False(vm.IsBusy); Assert.Equal(0, archives.Calls);
    }
    [Fact]
    public async Task OriginalReadThenCloseFailuresRemainOrderedAndUnknownCleanupBlocksAnotherPicker()
    {
        var a = new IOException("synthetic read"); var b = new IOException("synthetic close");
        var source = new Input(ProducerBytes()) { ReadFailure = a, CloseFailure = b };
        var files = new Files(source); var archives = new NoArchive();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files);
        var original = vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
        var result = await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(() => original);
        var work = Assert.IsType<Aquavelle.UI.Platform.SelectedStorageInputUse>(vm.SelectedInputWork);
        Assert.Same(a, work.FirstFailure); Assert.Same(a, result.BodyFailure); Assert.Same(b, Assert.Single(result.CleanupFailures));
        Assert.Same(result, work.OutcomeFailure); Assert.False(vm.HasSnapshotInspection); Assert.False(vm.IsBusy);
        Assert.Same(result, await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(() => vm.InspectProjectSnapshotCommand.ExecuteAsync(null)));
        Assert.Equal(1, files.Picks); Assert.Equal(1, source.Closes);
    }
    [Theory]
    [InlineData("clear")] [InlineData("stop")] [InlineData("dispose")]
    public async Task PendingOriginalReadIsJoinedAndClosedWithoutLateReportAfterRetirement(string retirement)
    {
        var source = new Input(ProducerBytes()) { Hold = true }; var files = new Files(source); var archives = new NoArchive();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files);
        Task? original = null; Task? stop = null; Exception? first = null; var failures = new PresentationCleanup();
        try
        {
            original = vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
            await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.IsType<Aquavelle.UI.Platform.SelectedStorageInputUse>(vm.SelectedInputWork);
            Assert.False(original.IsCompleted); Assert.False(work.ReadTask!.IsCompleted);
            if (retirement == "clear") vm.ClearSnapshotInspectionCommand.Execute(null);
            else if (retirement == "stop") { stop = vm.BeginStop(failures); Assert.False(stop.IsCompleted); }
            else vm.Dispose();
            Assert.False(original.IsCompleted); source.Release.TrySetResult();
            if (retirement == "clear") await original;
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => original);
            if (stop is not null) await stop; // Admission joins settlement; original cancellation stays on its actual Task.
            failures.ThrowIfFailed();
            Assert.False(vm.HasSnapshotInspection); Assert.Equal(1, source.Closes);
            Assert.Same(original, vm.InspectProjectSnapshotCommand.ExecutionTask);
            Assert.True(work.CloseReturned); Assert.Equal(1, files.Picks);
        }
        catch (Exception error) { first = error; }
        finally
        {
            source.Release.TrySetResult();
            await JoinPending(original, stop, first, retirement != "clear");
        }
    }
    [Fact]
    public async Task ClearDuringReturnedReportChangingPermanentlyRefusesTheOldPublication()
    {
        var archives = new NoArchive(); using var vm = new WorkspaceRecoveryViewModel(archives, archives, new Files(new(ProducerBytes())));
        vm.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.SnapshotInspection)) vm.ClearSnapshotInspectionCommand.Execute(null);
        };
        await vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
        Assert.False(vm.HasSnapshotInspection); Assert.NotNull(vm.SelectedInputWork!.ActualReturnedValue);
        Assert.True(vm.SelectedInputWork.CloseReturned); Assert.False(vm.IsBusy);
    }
    [Fact]
    public async Task ReturnedInspectionSurvivesPublicationFailureButItsDisplayIsClearedAndBusyReleased()
    {
        var first = new IOException("synthetic publication"); var archives = new NoArchive();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, new Files(new(ProducerBytes())));
        vm.PropertyChanged += (_, args) =>
        { if (args.PropertyName == nameof(vm.SnapshotInspection) && vm.HasSnapshotInspection) throw first; };
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => vm.InspectProjectSnapshotCommand.ExecuteAsync(null)));
        Assert.IsType<ProjectSnapshotInspection>(vm.SelectedInputWork!.ActualReturnedValue);
        Assert.True(vm.SelectedInputWork.CloseReturned); Assert.False(vm.HasSnapshotInspection); Assert.False(vm.IsBusy);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task LaterCancelledOrInvalidSelectionCannotLeaveThePreviousReportVisible(bool invalid)
    {
        var files = new Files(new(ProducerBytes())); var archives = new NoArchive();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files);
        await vm.InspectProjectSnapshotCommand.ExecuteAsync(null); Assert.True(vm.HasSnapshotInspection);
        files.Next = invalid ? new Input("AQVBACK1"u8.ToArray()) : null;
        if (invalid) await Assert.ThrowsAsync<InvalidDataException>(() => vm.InspectProjectSnapshotCommand.ExecuteAsync(null));
        else await vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
        Assert.False(vm.HasSnapshotInspection); Assert.False(vm.IsBusy); Assert.Equal(2, files.Picks);
    }
    [Fact]
    public async Task FinalBusyChangingFailureStillReleasesTheOriginalOwnerAfterFileClose()
    {
        var first = new IOException("synthetic busy release"); var source = new Input(ProducerBytes()); var archives = new NoArchive();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, new Files(source));
        vm.PropertyChanging += (_, args) =>
        { if (args.PropertyName == nameof(vm.IsBusy) && vm.IsBusy) throw first; };
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => vm.InspectProjectSnapshotCommand.ExecuteAsync(null)));
        Assert.False(vm.IsBusy); Assert.Equal(1, source.Closes); Assert.True(vm.SelectedInputWork!.CloseReturned);
    }
    [Fact]
    public async Task BorrowedBusyOwnerLossAndNewArchiveActionCannotReceiveOldInspectionPublication()
    {
        var source = new Input(ProducerBytes()) { Hold = true }; var files = new Files(source); var archives = new NoArchive();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files);
        Task? original = null; Exception? first = null;
        try
        {
            original = vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
            await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            vm.IsBusy = false; // Actual generated public setter permanently retires the original busy owner.
            await vm.ExportCommand.ExecuteAsync(null); var newerStatus = vm.Message;
            Assert.Equal(1, archives.Calls); Assert.False(original.IsCompleted);
            source.Release.TrySetResult(); await original;
            Assert.False(vm.HasSnapshotInspection); Assert.Equal(newerStatus, vm.Message);
            Assert.IsType<ProjectSnapshotInspection>(vm.SelectedInputWork!.ActualReturnedValue);
            Assert.True(vm.SelectedInputWork.CloseReturned); Assert.Equal(1, source.Closes);
        }
        catch (Exception error) { first = error; }
        finally
        {
            source.Release.TrySetResult();
            await JoinPending(original, null, first, false);
        }
    }
    [Theory]
    [InlineData("../private-secret.json")] [InlineData("C:\\private-secret.json")]
    [InlineData("https://private-secret.example/file")] [InlineData("bad\0private-secret")]
    public async Task ProviderNameHasItsOwnBoundedDisplayFallbackAndCannotExposePathOrUri(string name)
    {
        var files = new Files(new(ProducerBytes())) { ProviderName = name }; var archives = new NoArchive();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files);
        await vm.InspectProjectSnapshotCommand.ExecuteAsync(null);
        Assert.True(vm.HasSnapshotInspection); Assert.DoesNotContain("private-secret", vm.SnapshotInspectionFileName);
        Assert.Same(files.Selected, vm.SelectedInputWork!.SelectedReceiver);
        vm.ClearSnapshotInspectionCommand.Execute(null); Assert.Empty(vm.SnapshotInspectionFileName);
    }
    private static async Task JoinPending(Task? original, Task? stop, Exception? first, bool expectedCancellation)
    {
        var failures = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
        var observed = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        if (first is not null) observed.Add(first);
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        foreach (var task in new[] { original, stop })
        {
            if (task is null || !joined.Add(task)) continue;
            try { await task; }
            catch (OperationCanceledException) when (expectedCancellation) { }
            catch (Exception error)
            { if (observed.Add(error)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.ThrowIfFailed();
    }
    private sealed class Files(Input? input) : ILocalAttachmentFiles
    {
        internal Input? Next { get; set; } = input;
        internal string ProviderName { get; init; } = "untrusted.aqv";
        internal int Picks { get; private set; } internal int Saves { get; private set; }
        internal ChosenAttachment? Selected { get; private set; }
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
        { Picks++; Selected = Next is { } source ? new(ProviderName, "application/octet-stream", source) : null; return Task.FromResult(Selected); }
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream source, CancellationToken ct = default)
        { Saves++; throw new InvalidOperationException("No destination belongs to local inspection."); }
    }
    private sealed class Input(byte[] bytes) : Stream
    {
        private int position;
        internal bool Hold { get; init; } internal Exception? ReadFailure { get; init; } internal Exception? CloseFailure { get; init; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Closes { get; private set; } internal bool EofObserved { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => new(ReadCore(buffer, ct));
        private async Task<int> ReadCore(Memory<byte> buffer, CancellationToken ct)
        {
            Entered.TrySetResult(); if (Hold) await Release.Task; ct.ThrowIfCancellationRequested();
            if (ReadFailure is { } first) throw first;
            var count = Math.Min(buffer.Length, bytes.Length - position);
            bytes.AsMemory(position, count).CopyTo(buffer); position += count;
            if (count == 0) EofObserved = true; return count;
        }
        public override ValueTask DisposeAsync()
        { Closes++; return CloseFailure is { } error ? new(Task.FromException(error)) : ValueTask.CompletedTask; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    private sealed class NoArchive : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        internal int Calls { get; private set; }
        private Exception WrongPath() { Calls++; return new InvalidOperationException("Inspection must not enter an archive or destination."); }
        public Task ExportAsync(Stream stream, string password, CancellationToken ct = default) => throw WrongPath();
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream stream, string password, CancellationToken ct = default) => throw WrongPath();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool preferences, CancellationToken ct = default) => throw WrongPath();
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream stream, CancellationToken ct = default) => throw WrongPath();
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => throw WrongPath();
    }
}
