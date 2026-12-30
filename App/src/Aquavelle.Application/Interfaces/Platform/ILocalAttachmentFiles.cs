// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.Interfaces.Platform;

/// <summary>Ordered original release failures for one selected input; no release is retried.</summary>
public sealed class SelectedStorageInputCleanupException : AggregateException
{
    public object SelectedReceiver { get; }
    public Exception? BodyFailure { get; }
    public IReadOnlyList<Exception> CleanupFailures { get; }
    public SelectedStorageInputCleanupException(object receiver, Exception? bodyFailure, IReadOnlyList<Exception> cleanupFailures)
        : base("Selected input release did not complete.", bodyFailure is null ? cleanupFailures : new[] { bodyFailure }.Concat(cleanupFailures))
    {
        SelectedReceiver = receiver; BodyFailure = bodyFailure;
        CleanupFailures = Array.AsReadOnly(cleanupFailures.ToArray());
    }
}

public sealed class ChosenAttachment(string fileName, string contentType, Stream stream, IDisposable? owner = null) : IAsyncDisposable
{
    public string FileName { get; } = fileName;
    public string ContentType { get; } = contentType;
    public Stream Stream { get; } = stream;
    private int _closeStarted;
    private volatile Task? _closeTask;
    public bool StreamCloseAttempted { get; private set; }
    public ValueTask? OriginalStreamClose { get; private set; }
    public bool OwnerCloseAttempted { get; private set; }
    public Task? CloseTask => _closeTask;
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closeStarted, 1) != 0)
            return _closeTask is { } original ? new(original)
                : throw new InvalidOperationException("The original selected input close has not returned its task.");
        var actual = CloseOnceAsync(); _closeTask = actual;
        return new(actual);
    }
    private async Task CloseOnceAsync()
    {
        var failures = new List<Exception>(2);
        StreamCloseAttempted = true;
        try { var actual = Stream.DisposeAsync(); OriginalStreamClose = actual; await actual; }
        catch (Exception error) { failures.Add(error); }
        if (owner is not null)
        {
            OwnerCloseAttempted = true;
            try { owner.Dispose(); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new SelectedStorageInputCleanupException(this, null, failures);
    }
}
public interface ILocalAttachmentFiles
{
    Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default);
    /// <summary>
    /// Saves completed attachment bytes without opening an existing destination before commit.
    /// Returns Saved=false when the picker is cancelled; unsupported providers refuse before
    /// writable access. Cancellation is checked before commit, and the caller owns the stream.
    /// </summary>
    Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default);
}

/// <summary>A completed attachment remains saved when releasing its destination handle fails.</summary>
public sealed record LocalAttachmentExportResult(bool Saved, Exception? CleanupFailure = null);
