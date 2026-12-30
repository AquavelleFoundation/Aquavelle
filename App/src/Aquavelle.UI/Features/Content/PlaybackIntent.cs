// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts.Media;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Features.Content;

/// <summary>A single user playback request; the feature's existing admission owns its work.</summary>
internal sealed class PlaybackIntent
{
    private readonly CancellationTokenSource _cancellation;
    private bool _cancelled;
    private bool _finished;
    private Exception? _cancelFailure;
    private Task _request = Task.CompletedTask;
    private Task _open = Task.CompletedTask;
    public Task Completion { get; private set; } = Task.CompletedTask;
    public PlaybackIntent(CancellationToken context)
    {
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(context);
        Token = _cancellation.Token;
    }
    public CancellationToken Token { get; }
    public bool IsCurrent => !_cancelled && !Token.IsCancellationRequested;
    public bool IsStopped => _cancelled;

    public Task Start(Func<Task> request) => Completion = RunAsync(request);
    public Task Stop()
    {
        if (!_cancelled)
        {
            _cancelled = true; // Invalidate before running any cancellation callbacks.
            if (!_finished)
                try { _cancellation.Cancel(); }
                catch (Exception error) { _cancelFailure = error; }
        }
        return Completion;
    }
    public Task OpenAsync(IMediaPlayback playback, MediaPlaybackRequest request)
    {
        Token.ThrowIfCancellationRequested();
        try { return _open = playback.OpenAsync(request, Token); } // Retain the original native task, including its cleanup.
        catch (Exception error)
        {
            // RequestAsync presents synchronous dispatch errors too; shutdown must retain the original failure.
            _open = Task.FromException(error);
            throw;
        }
    }
    private async Task RunAsync(Func<Task> request)
    {
        // Publish Completion before RequestAsync can synchronously notify navigation observers.
        await Task.Yield();
        var failures = new PresentationCleanup();
        Exception? requestFailure = null;
        try { _request = request(); await _request; }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
        catch (Exception error) { requestFailure = error; failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        // RequestAsync presents service errors. A native task failure must also remain available to shutdown.
        try { await _open; }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!ReferenceEquals(error, requestFailure))
                failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
        }
        if (_cancelFailure is { } cancellationFailure)
            failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cancellationFailure).Throw());
        _finished = true;
        failures.Attempt(_cancellation.Dispose);
        failures.ThrowIfFailed();
    }
}
