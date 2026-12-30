// SPDX-License-Identifier: MPL-2.0
using Avalonia.Platform.Storage;
using Aquavelle.Application.Interfaces.Platform;
using Innvt.Framework.Avalonia.Presentation;
using System.Runtime.ExceptionServices;
namespace Aquavelle.UI.Platform;

/// <summary>Keeps the platform picker file alive until its caller finishes the stream.</summary>
internal sealed class StorageFileStream(Stream inner, IStorageFile file) : Stream
{
    private int _disposeStarted;
    private volatile Task? _closeTask;
    private Exception? _syncCloseFailure;
    private volatile bool _syncCloseReturned;
    internal ValueTask? OriginalStreamClose { get; private set; }
    internal bool FileCloseAttempted { get; private set; }

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => inner.Read(buffer);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => inner.ReadAsync(buffer, ct);
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void SetLength(long value) => inner.SetLength(value);
    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => inner.WriteAsync(buffer, ct);
    protected override void Dispose(bool disposing)
    {
        if (!disposing) { base.Dispose(false); return; }
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            if (_closeTask is { } original)
            {
                if (!original.IsCompleted) throw new InvalidOperationException("The original selected input close is still pending.");
                original.GetAwaiter().GetResult();
            }
            if (!_syncCloseReturned && _closeTask is null) throw new InvalidOperationException("The original selected input close has not returned.");
            if (_syncCloseFailure is { } failure) ExceptionDispatchInfo.Capture(failure).Throw();
            return;
        }
        var failures = new List<Exception>(2);
        try { inner.Dispose(); } catch (Exception error) { failures.Add(error); }
        FileCloseAttempted = true;
        try { file.Dispose(); } catch (Exception error) { failures.Add(error); }
        base.Dispose(true);
        if (failures.Count != 0)
            _syncCloseFailure = failures.Count == 1 ? failures[0] : new SelectedStorageInputCleanupException(this, null, failures);
        _syncCloseReturned = true;
        if (_syncCloseFailure is { } closeFailure) ExceptionDispatchInfo.Capture(closeFailure).Throw();
    }
    public override ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            if (_closeTask is { } original) return new(original);
            if (!_syncCloseReturned) throw new InvalidOperationException("The original selected input close has not returned its task.");
            if (_syncCloseFailure is { } failure) ExceptionDispatchInfo.Capture(failure).Throw();
            return ValueTask.CompletedTask;
        }
        var actual = CloseOnceAsync(); _closeTask = actual;
        return new(actual);
    }
    private async Task CloseOnceAsync()
    {
        var failures = new List<Exception>(2);
        try { var actual = inner.DisposeAsync(); OriginalStreamClose = actual; await actual; }
        catch (Exception error) { failures.Add(error); }
        FileCloseAttempted = true;
        try { file.Dispose(); } catch (Exception error) { failures.Add(error); }
        GC.SuppressFinalize(this);
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new SelectedStorageInputCleanupException(this, null, failures);
    }
}

/// <summary>One product-selected input body and its original once-only release, retained by its existing VM owner.</summary>
internal sealed class SelectedStorageInputUse
{
    internal Task? PickerTask { get; private set; }
    internal Task? BodyTask { get; private set; }
    internal Task? RequestTask { get; set; }
    internal Task? UnderlyingServiceTask { get; set; }
    internal Task? ReadTask { get; set; }
    internal object? ActualReturnedValue { get; set; }
    internal Task? UseTask { get; private set; }
    internal object? SelectedReceiver { get; private set; }
    internal ValueTask? OriginalClose { get; private set; }
    internal bool CloseAttempted { get; private set; }
    internal bool CloseReturned { get; private set; }
    internal Exception? FirstFailure { get; private set; }
    internal Exception? OutcomeFailure { get; private set; }
    internal IReadOnlyList<Exception> CleanupFailures { get; private set; } = Array.Empty<Exception>();
    internal bool HasUnknownCleanup => CleanupFailures.Count != 0;
    internal static SelectedStorageInputUse Begin(ref SelectedStorageInputUse? latest)
    {
        // Keep the original selected receiver after an uncertain release. New text and unrelated
        // operations remain usable, but another picker must not replay or discard this outcome.
        if (latest is { HasUnknownCleanup: true, OutcomeFailure: { } failure }) ExceptionDispatchInfo.Capture(failure).Throw();
        // A context transition can clear IsBusy without retiring the old selected use. Keep its
        // receiver before its Task is installed and until that original Task actually settles.
        if (latest is { } previous && previous.UseTask is not { IsCompleted: true })
            throw new InvalidOperationException("The original selected input operation has not finished.");
        var work = new SelectedStorageInputUse(); latest = work; return work;
    }
    internal Task UseAttachmentAsync(ILocalAttachmentFiles files, CancellationToken ct, Func<ChosenAttachment, Task> body)
    { var actual = AttachmentCoreAsync(files, ct, body); UseTask = actual; return actual; }
    private async Task AttachmentCoreAsync(ILocalAttachmentFiles files, CancellationToken ct, Func<ChosenAttachment, Task> body)
    {
        ChosenAttachment? selected = null;
        try
        {
            var picker = files.ChooseAttachmentAsync(ct); PickerTask = picker;
            selected = await picker; SelectedReceiver = selected;
            if (selected is not null) { var actual = body(selected); BodyTask = actual; await actual; }
        }
        catch (Exception error) { ObserveBodyFailure(error); }
        if (selected is not null) await CloseAsync(selected);
        ThrowOutcome();
    }
    internal Task UseRestoreAsync(Aquavelle.Application.Interfaces.Platform.IWorkspaceArchiveFiles files, CancellationToken ct,
        Func<Stream, Task> body, Action cancelled)
    { var actual = RestoreCoreAsync(files, ct, body, cancelled); UseTask = actual; return actual; }
    private async Task RestoreCoreAsync(Aquavelle.Application.Interfaces.Platform.IWorkspaceArchiveFiles files, CancellationToken ct,
        Func<Stream, Task> body, Action cancelled)
    {
        Stream? selected = null;
        try
        {
            var picker = files.ChooseRestoreAsync(ct); PickerTask = picker;
            selected = await picker; SelectedReceiver = selected;
            if (selected is null) cancelled();
            else { var actual = body(selected); BodyTask = actual; await actual; }
        }
        catch (Exception error) { ObserveBodyFailure(error); }
        if (selected is not null) await CloseAsync(selected);
        ThrowOutcome();
    }
    private void ObserveBodyFailure(Exception error)
    {
        if (error is SelectedStorageInputCleanupException selected)
        {
            SelectedReceiver ??= selected.SelectedReceiver;
            FirstFailure = selected.BodyFailure ?? selected.CleanupFailures[0];
            CleanupFailures = selected.CleanupFailures;
            OutcomeFailure = selected;
        }
        else { FirstFailure = error; OutcomeFailure = error; }
    }
    private async Task CloseAsync(IAsyncDisposable selected)
    {
        CloseAttempted = true;
        try { var actual = selected.DisposeAsync(); OriginalClose = actual; await actual; CloseReturned = true; }
        catch (Exception error)
        {
            CleanupFailures = error is SelectedStorageInputCleanupException cleanup ? cleanup.CleanupFailures : Array.AsReadOnly(new[] { error });
            var body = FirstFailure;
            FirstFailure ??= CleanupFailures[0];
            OutcomeFailure = new SelectedStorageInputCleanupException(selected, body, CleanupFailures);
        }
    }
    private void ThrowOutcome()
    { if (OutcomeFailure is { } error) ExceptionDispatchInfo.Capture(error).Throw(); }
    internal static async Task JoinOriginalStopAsync(Task original, PresentationCleanup failures, Func<SelectedStorageInputUse?> current)
    {
        try { await original; }
        finally
        {
            if (current() is { HasUnknownCleanup: true, OutcomeFailure: { } error })
                failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw());
        }
    }
}
