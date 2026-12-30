// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Services;
using Aquavelle.UI;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Core.Lifetime;
using Microsoft.Extensions.DependencyInjection;

namespace Aquavelle.Platform.Desktop.Services;

/// <summary>The actual opt-in synchronous App loop and independent outer return receiver.</summary>
/// <remarks>No default native/SQL/domain/writer/provider/recovery supplier is implemented here.
/// The original caller must create continuing inputs naming this operation and SAME Producer.FullTask,
/// construct/capture/receive/bootstrap its actual existing-profile frame, then call RunOnce directly.
/// Keep this receiver, all original Tasks/partials and DI provider through independent common final.
/// Upgrade and first-use are deliberately refused: no ended cold baseline is passed to initialization.</remarks>
internal sealed class DesktopOriginalLoop : IOriginalSynchronousLoopBody
{
    private readonly LocalStorageIdentity _storage;
    private readonly string[] _arguments;
    private readonly object _owner, _instance;
    private readonly ulong _version;
    private readonly Thread _thread = Thread.CurrentThread;
    private readonly Action _outerProviderPolicy;
    private DesktopExistingProfileCallFrame? _profile;
    private IOriginalOrdinaryProfileContinuationInputs? _continuation;
    private App? _app;
    private object? _receivedContinuationOperation;
    private Task? _receivedContinuationTask;
    private bool _profileReceived, _appReceived, _runEntered, _runCallStopped;
    private Exception? _actualRunFailure;
    internal int? ActualRunResult { get; private set; }
    internal Task? OuterProviderDisposalTask { get; private set; }
    internal OriginalSynchronousLoopProducer Producer { get; }
    internal Action<IServiceCollection> ActualContinuingServices { get; }
    internal DesktopOriginalLoop(LocalStorageIdentity storage, string[] arguments,
        object originalOwner, object originalInstance, ulong bindingVersion,
        Action<IServiceCollection> actualContinuingServices, Action actualOuterProviderDisposalPolicy,
        int laterFailureCapacity)
    {
        ArgumentNullException.ThrowIfNull(storage); ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(originalOwner); ArgumentNullException.ThrowIfNull(originalInstance);
        ArgumentNullException.ThrowIfNull(actualContinuingServices); ArgumentNullException.ThrowIfNull(actualOuterProviderDisposalPolicy);
        if (bindingVersion == 0) throw new ArgumentOutOfRangeException(nameof(bindingVersion));
        _storage = storage; _arguments = (string[])arguments.Clone(); _owner = originalOwner; _instance = originalInstance; _version = bindingVersion;
        ActualContinuingServices = actualContinuingServices; _outerProviderPolicy = actualOuterProviderDisposalPolicy;
        Producer = new OriginalSynchronousLoopProducer(this, this, laterFailureCapacity);
    }
    internal void ReceiveOriginalProfileOnce(DesktopExistingProfileCallFrame sameFrame,
        IOriginalOrdinaryProfileContinuationInputs sameActualContinuation)
    {
        RequireOriginalThread();
        if (_profileReceived || _runEntered) throw new InvalidOperationException("The original profile was already received or entered.");
        _profileReceived = true; _profile = sameFrame; _continuation = sameActualContinuation;
        ArgumentNullException.ThrowIfNull(sameFrame); ArgumentNullException.ThrowIfNull(sameActualContinuation);
        _receivedContinuationOperation = sameActualContinuation.OriginalContinuationOperation;
        _receivedContinuationTask = sameActualContinuation.OriginalContinuationFullTask; // Retain both raw returns before association checks.
        if (!ReferenceEquals(_receivedContinuationOperation, this)
            || !ReferenceEquals(_receivedContinuationTask, Producer.FullTask))
            throw new InvalidOperationException("The genuine continuation must retain this same original loop operation/full Task.");
    }
    internal void ReceiveOriginalAppOnce(App sameApp)
    {
        RequireOriginalThread();
        if (!_runEntered || !Producer.RunIsActive || _appReceived) throw new InvalidOperationException("Unexpected original App construction.");
        _appReceived = true; _app = sameApp;
        ArgumentNullException.ThrowIfNull(sameApp);
        if (!ReferenceEquals(sameApp.OriginalDesktopLoop, Producer)) throw new InvalidOperationException("The App has a different loop producer.");
    }
    internal int RunOnce()
    {
        RequireOriginalThread();
        if (_runEntered) throw new InvalidOperationException("The original App loop was already entered.");
        _runEntered = true;
        try { var actual = Producer.RunOnce(); ActualRunResult = actual; return actual; }
        catch (Exception actual) { _actualRunFailure = actual; throw; }
        finally { _runCallStopped = true; }
    }
    public void CheckOriginalEntry(OriginalSynchronousLoopProducer sameProducer)
    {
        RequireOriginalThread();
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("This route is the actual Darwin existing-profile composition only.");
        var frame = _profile ?? throw new InvalidOperationException("The real existing-profile frame is missing.");
        var continuation = _continuation ?? throw new InvalidOperationException("The real ordinary continuation inputs are missing.");
        if (!ReferenceEquals(sameProducer, Producer) || !frame.CompletedCaptureReceived || !frame.BootstrapReturned
            || frame.CapturedOriginalBinding is null || frame.CapturedOriginalStartup != StartupDisposition.CurrentSchemaNoMigration
            || frame.ReturnFullTask is not null || frame.LifecycleFullTask is not null
            || !ReferenceEquals(_receivedContinuationOperation, this)
            || !ReferenceEquals(_receivedContinuationTask, Producer.FullTask))
            throw new InvalidOperationException("The actual existing current-schema bootstrap/continuation has not returned.");
        // This is the genuine original native/current-store/writer/recovery policy, not an App default approver.
        continuation.CheckOriginalNonReenteringContinuation(_owner, _instance, _version, this, Producer.FullTask);
        // A reentrant original policy cannot retire this construction and then start the old loop.
        if (frame.ReturnFullTask is not null || frame.LifecycleFullTask is not null
            || frame.Construction is not { } construction
            || !ReferenceEquals(construction.OriginalContinuingCompoundProviderBinding, frame.CapturedOriginalBinding))
            throw new InvalidOperationException("The original continuing frame changed during its entry policy.");
    }
    public int RunOriginalLoop(OriginalSynchronousLoopProducer sameProducer)
    {
        RequireOriginalThread();
        if (!ReferenceEquals(sameProducer, Producer)) throw new InvalidOperationException("Different loop producer.");
        return Program.RunOriginalAvaloniaLoop(_storage, _arguments, this);
    }
    public void CheckOriginalChildrenReturned(OriginalSynchronousLoopProducer sameProducer,
        object actualChildrenReceiver, Task exactChildrenFullTask)
    {
        RequireOriginalThread();
        (_app ?? throw new InvalidOperationException("The original App was not received."))
            .CheckOriginalDesktopChildrenReturned(sameProducer, actualChildrenReceiver, exactChildrenFullTask);
    }
    /// <summary>The actual App invokes this retained outside-owner check immediately before provider disposal.</summary>
    /// <remarks>The caller observes SAME Producer.FullTask and invokes frame.ReturnOnceAsync separately.
    /// This neither starts that final nor uses a completed Task as native/provider authority.</remarks>
    internal void CheckOriginalOuterProviderEligibility(App sameApp, OriginalSynchronousLoopProducer sameProducer)
    {
        RequireOriginalThread();
        if (!ReferenceEquals(sameApp, _app) || !ReferenceEquals(sameProducer, Producer))
            throw new InvalidOperationException("Different original App or loop producer.");
        if (!_runCallStopped || Producer.IsHeld || !Producer.FullTask.IsCompleted || (!ActualRunResult.HasValue && _actualRunFailure is null))
            throw new InvalidOperationException("The actual loop call/full Task has not returned.");
        var frame = _profile ?? throw new InvalidOperationException("The original profile is missing.");
        if (frame.ReturnFullTask is not { IsCompletedSuccessfully: true } || frame.LifecycleFullTask is not { IsCompletedSuccessfully: true })
            throw new InvalidOperationException("The independent original common final has not returned successfully.");
        _outerProviderPolicy(); // Mandatory actual final/native/resource eligibility; no default implementation.
    }
    /// <summary>Only the independent caller enters here AFTER receiving RunOnce return/throw and common final.</summary>
    internal Task DisposeOuterProviderOnceAsync()
    {
        RequireOriginalThread();
        var actual = (_app ?? throw new InvalidOperationException("The original App is missing."))
            .DisposeOriginalDesktopProviderOnceAsync(Producer);
        OuterProviderDisposalTask = actual; return actual;
    }
    private void RequireOriginalThread()
    { if (!ReferenceEquals(Thread.CurrentThread, _thread)) throw new InvalidOperationException("Use the original serialized Desktop thread."); }
}
