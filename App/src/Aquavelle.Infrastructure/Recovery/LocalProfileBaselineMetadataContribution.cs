// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Infrastructure.Recovery;

/// <summary>Copies the existing App manifest through the original baseline's metadata port.</summary>
/// <remarks>
/// This adapter owns immutable metadata and its own read use only. The supplied original
/// consistency scope must already exist and remain owned by the caller. Neither the manifest
/// nor this adapter establishes a complete census, live source currentness, safe absence,
/// provider recovery, native ownership or permission to capture or migrate. No startup
/// composition is supplied here. Diagnostic references are inspected after the original call
/// returns; retaining them does not retire the caller's scope, output or failure receiver.
/// </remarks>
public sealed class LocalProfileBaselineMetadataContribution :
    IOriginalBaselineContribution, IOriginalBaselineContributionCapture
{
    private readonly IOriginalBaselineConsistencyScope _originalConsistencyScope;
    private readonly byte[] _metadata;
    private readonly TaskCompletionSource<IOriginalBaselineContributionCapture> _capture =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Exception> _failures = new(2);
    private readonly ReadOnlyCollection<Exception> _failureView;
    private IOriginalBaselineFailureReceiver? _originalErrors;
    private Exception? _firstFailure;
    private bool _started;
    private bool _copyAttempted;
    private bool _readUseReturned;
    private int _activeCall;

    public LocalProfileBaselineMetadataContribution(object originalOwnerFrame,
        LocalProfileBaselineManifest originalManifest,
        IOriginalBaselineConsistencyScope originalConsistencyScope,
        long maximumTotalPayloadBytes, int outputSlot)
    {
        ArgumentNullException.ThrowIfNull(originalOwnerFrame);
        ArgumentNullException.ThrowIfNull(originalManifest);
        ArgumentNullException.ThrowIfNull(originalConsistencyScope);
        ArgumentOutOfRangeException.ThrowIfNegative(outputSlot);
        OriginalOwnerFrame = originalOwnerFrame;
        OriginalReference = originalManifest;
        _originalConsistencyScope = originalConsistencyScope;
        OutputSlot = outputSlot;
        _failureView = _failures.AsReadOnly();
        // The existing codec validates the finite payload budget, metadata and immutable
        // manifest. Its new byte array is never exposed to a caller for mutation.
        _metadata = LocalProfileBaselineManifestCodec.Serialize(originalManifest, maximumTotalPayloadBytes);
    }

    public object OriginalOwnerFrame { get; }
    public object OriginalReference { get; }
    public OriginalBaselineContributionKind Kind => OriginalBaselineContributionKind.RequiredMetadata;
    public OriginalBaselineContributionMode Mode => OriginalBaselineContributionMode.PrivateCopy;
    public int OutputSlot { get; }
    public int MetadataByteLength => _metadata.Length;
    public Task<IOriginalBaselineContributionCapture> OriginalCaptureTask => _capture.Task;
    public IOriginalBaselineByteSink? OriginalOutput { get; private set; }
    public Exception? FirstFailure => _firstFailure;

    /// <summary>The actual FIRST, then any actual failure-recorder error, without flattening or replacement.</summary>
    public IReadOnlyList<Exception> Failures => _failureView;

    public Task<IOriginalBaselineContributionCapture> StartOriginalCapture(IOriginalBaselineFailureReceiver actualErrors)
    {
        ArgumentNullException.ThrowIfNull(actualErrors);
        EnterCall();
        try
        {
            if (_started) throw InvalidUse();
            _started = true;
            _originalErrors = actualErrors; // Retain the actual receiver before its scope can fail.
            // Core starts contributions before entering its one synchronous store scope.
            // Preparing this immutable receiver must not require that later dynamic loan.
            _capture.SetResult(this);
            return _capture.Task;
        }
        finally { LeaveCall(); }
    }

    public void CheckOriginalCurrentness()
    {
        EnterCall();
        try
        {
            RequireCapturedReadUse();
            try
            {
                _originalConsistencyScope.CheckOriginalContinuingScope();
                RequireCapturedReadUse();
            }
            catch (Exception first) { RetainOriginalFailure(first); throw; }
        }
        finally { LeaveCall(); }
    }

    public void InvokeOriginalConfidentialCopy(IOriginalBaselineByteSink exactOutput)
    {
        ArgumentNullException.ThrowIfNull(exactOutput);
        EnterCall();
        try
        {
            RequireCapturedReadUse();
            if (_copyAttempted) throw InvalidUse();
            _copyAttempted = true; // A failed or uncertain output is never automatically resent.
            OriginalOutput = exactOutput;
            try
            {
                _originalConsistencyScope.CheckOriginalContinuingScope();
                RequireCapturedReadUse();
                exactOutput.WriteOriginalBytes(_metadata);
                _originalConsistencyScope.CheckOriginalContinuingScope();
                RequireCapturedReadUse();
            }
            catch (Exception first) { RetainOriginalFailure(first); throw; }
        }
        finally { LeaveCall(); }
    }

    public void VerifyOriginalRetainedRecovery() => throw new NotSupportedException(
        "This contribution copies metadata; it does not retain a recoverable provider or store in place.");

    public void ReturnOriginalBaselineReadUseOnce()
    {
        EnterCall();
        try
        {
            if (!_started || !_capture.Task.IsCompletedSuccessfully || _readUseReturned) throw InvalidUse();
            _readUseReturned = true;
            // Only this immutable metadata read use ends. The original caller returns its
            // consistency/provider/native loans after joining all actual users and readers.
        }
        finally { LeaveCall(); }
    }

    private void RequireCapturedReadUse()
    {
        if (_firstFailure is { } first) ExceptionDispatchInfo.Throw(first);
        if (!_started || !_capture.Task.IsCompletedSuccessfully || _readUseReturned) throw InvalidUse();
    }

    private void RetainOriginalFailure(Exception first)
    {
        if (_firstFailure is not null) return;
        _firstFailure = first;
        _failures.Add(first);
        try { _originalErrors!.ReceiveOriginalFailure(this, first, null); }
        catch (Exception recorderFailure) { _failures.Add(recorderFailure); }
        // A recorder failure remains separately retained; it cannot replace the thrown
        // FIRST or erase the original Task's already returned immutable receiver.
    }

    private void EnterCall()
    {
        if (Interlocked.CompareExchange(ref _activeCall, 1, 0) != 0) throw InvalidUse();
    }
    private void LeaveCall() => Volatile.Write(ref _activeCall, 0);
    private static InvalidOperationException InvalidUse() => new(
        "The original metadata contribution is not available for this repeated, concurrent or ended use.");
}
