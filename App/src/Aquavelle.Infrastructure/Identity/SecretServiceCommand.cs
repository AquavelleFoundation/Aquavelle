// SPDX-License-Identifier: MPL-2.0
using System.Runtime.ExceptionServices;

namespace Aquavelle.Infrastructure.Identity;

public enum SecretServiceCommandKind { Lookup, Store, Clear }

/// <summary>The ports of one already-started, caller-owned Secret Service child.</summary>
/// <remarks>
/// These immutable ports refer to the original child and its original streams. They do not
/// start a process, admit a provider, or establish native ownership. Exit observation must
/// return the original uncancelled producer Task. The command's budget never cancels it.
/// Delegates/Tasks can retain sensitive state; never serialize or log this object graph.
/// </remarks>
public sealed class SecretServiceCommandChild
{
    internal readonly Func<Task<string>> ReadOutput;
    internal readonly Func<Task<string>> ReadError;
    internal readonly Func<Task> WaitForExit;
    internal readonly Func<string, Task> WriteInput;
    internal readonly Action CloseInput;
    internal readonly Func<bool> HasExited;
    internal readonly Func<int> ExitCode;
    internal readonly Action Stop;
    internal readonly Action Dispose;

    public object ChildReceiver { get; }
    public object InputReceiver { get; }
    public object OutputReceiver { get; }
    public object ErrorReceiver { get; }

    public SecretServiceCommandChild(object childReceiver, object inputReceiver,
        object outputReceiver, object errorReceiver, Func<Task<string>> readOutput,
        Func<Task<string>> readError, Func<Task> waitForExit, Func<string, Task> writeInput,
        Action closeInput, Func<bool> hasExited, Func<int> exitCode, Action stop, Action dispose)
    {
        ArgumentNullException.ThrowIfNull(childReceiver); ArgumentNullException.ThrowIfNull(inputReceiver);
        ArgumentNullException.ThrowIfNull(outputReceiver); ArgumentNullException.ThrowIfNull(errorReceiver);
        ArgumentNullException.ThrowIfNull(readOutput); ArgumentNullException.ThrowIfNull(readError);
        ArgumentNullException.ThrowIfNull(waitForExit); ArgumentNullException.ThrowIfNull(writeInput);
        ArgumentNullException.ThrowIfNull(closeInput); ArgumentNullException.ThrowIfNull(hasExited);
        ArgumentNullException.ThrowIfNull(exitCode); ArgumentNullException.ThrowIfNull(stop);
        ArgumentNullException.ThrowIfNull(dispose);
        ChildReceiver = childReceiver; InputReceiver = inputReceiver;
        OutputReceiver = outputReceiver; ErrorReceiver = errorReceiver;
        ReadOutput = readOutput; ReadError = readError; WaitForExit = waitForExit;
        WriteInput = writeInput; CloseInput = closeInput; HasExited = hasExited;
        ExitCode = exitCode; Stop = stop; Dispose = dispose;
    }
}

public enum SecretServiceFailurePhase
{
    BudgetStart, OutputStart, ErrorStart, ExitStart, InputStart, InputReturn, InputClose,
    ObservationBudget, ExitStatus, Stop, OutputReturn, ErrorReturn, ExitReturn, ExitCode,
    Dispose, BudgetCancellation, CommandObservation, CloseJoin, ObservationReporting
}

/// <summary>Bounded private facts for one original command, never a portable credential record.</summary>
/// <remarks>
/// No stdin, credential bytes, token, stdout value or stderr value is stored in this receipt.
/// Exact receiver/Task/error references necessarily can retain sensitive state in memory.
/// The returned result belongs to the original caller; this graph must not be exported/logged.
/// Local terminal observations do not certify provider effects, native retirement or rollback.
/// A synchronous port throw retains an explicit absent Task, never a completed substitute.
/// </remarks>
public sealed class SecretServiceCommandReceipt
{
    private readonly Exception?[] _errors = new Exception?[24];
    private readonly object?[] _receivers = new object?[24];
    private readonly SecretServiceFailurePhase[] _phases = new SecretServiceFailurePhase[24];
    internal SecretServiceCommandReceipt(SecretServiceCommandKind kind, SecretServiceCommandChild child)
    { Kind = kind; OriginalPorts = child; }

    public SecretServiceCommandKind Kind { get; }
    public SecretServiceCommandChild OriginalPorts { get; }
    public Task? OriginalCommandTask { get; internal set; }
    public Task<string>? OriginalOutputTask { get; internal set; }
    public Task<string>? OriginalErrorTask { get; internal set; }
    public Task? OriginalExitTask { get; internal set; }
    public Task? OriginalInputTask { get; internal set; }
    public Task? ObservationBudgetTask { get; internal set; }
    /// <summary>A composite observer, never a replacement exit/input/reader producer.</summary>
    public Task? GraphObservationTask { get; internal set; }
    /// <summary>The latest actual WhenAny observer and its returned original Task.</summary>
    public Task<Task>? LastObservationTask { get; internal set; }
    public Task? LastObservationWinnerTask { get; internal set; }
    public bool OutputEntered { get; internal set; }
    public bool ErrorEntered { get; internal set; }
    public bool ExitEntered { get; internal set; }
    public bool InputEntered { get; internal set; }
    public bool InputReturnObserved { get; internal set; }
    public bool OutputReturnObserved { get; internal set; }
    public bool ErrorReturnObserved { get; internal set; }
    public bool ExitReturnObserved { get; internal set; }
    public bool InputCloseEntered { get; internal set; }
    public bool InputCloseReturned { get; internal set; }
    public bool StopEntered { get; internal set; }
    public bool StopDecisionEntered { get; internal set; }
    public bool StopReturned { get; internal set; }
    public bool DisposeEntered { get; internal set; }
    public bool DisposeReturned { get; internal set; }
    public bool BudgetExpired { get; internal set; }
    public bool OriginalGraphTerminal { get; internal set; }
    public bool ChildExitObserved { get; internal set; }
    public bool ExitCodeObserved { get; internal set; }
    public int? ReceivedExitCode { get; internal set; }
    public bool OutcomeUnknown { get; internal set; }
    public Task? OriginalCloseTask { get; internal set; }
    public Exception? FirstFailure { get; private set; }
    public object? FirstFailureReceiver { get; private set; }
    public int FailureCount { get; private set; }
    public bool FailureHistoryIncomplete { get; private set; }
    public object? FirstOverflowReceiver { get; private set; }
    public Exception? FirstOverflowFailure { get; private set; }

    public Exception GetFailure(int index)
    { ValidateIndex(index); return _errors[index]!; }
    public object GetFailureReceiver(int index)
    { ValidateIndex(index); return _receivers[index]!; }
    public SecretServiceFailurePhase GetFailurePhase(int index)
    { ValidateIndex(index); return _phases[index]; }
    private void ValidateIndex(int index)
    { if ((uint)index >= (uint)FailureCount) throw new ArgumentOutOfRangeException(nameof(index)); }

    internal void Record(SecretServiceFailurePhase phase, object receiver, Exception error)
    {
        if (FirstFailure is null) { FirstFailureReceiver = receiver; FirstFailure = error; }
        if (FailureCount == _errors.Length)
        {
            FirstOverflowReceiver ??= receiver; FirstOverflowFailure ??= error;
            FailureHistoryIncomplete = true; OutcomeUnknown = true; return;
        }
        _receivers[FailureCount] = receiver; _errors[FailureCount] = error;
        _phases[FailureCount++] = phase;
    }
}

/// <summary>Retains a failed command and its original unresolved resources without retrying it.</summary>
public sealed class SecretServiceCommandFailure : Exception
{
    internal SecretServiceCommandFailure(SecretServiceCommandReceipt receipt)
        : base(receipt.OutcomeUnknown
            ? "The original Secret Service command has an unresolved outcome."
            : "The original Secret Service command reported multiple failures.", receipt.FirstFailure)
    { Receipt = receipt; }
    public SecretServiceCommandReceipt Receipt { get; }
}

public readonly record struct SecretServiceCommandResult(int Code, string Output);

/// <summary>A product-specific observer of one original Secret Service command under one budget.</summary>
/// <remarks>
/// The existing provider serializes entry and calls RequireAvailable BEFORE starting a child.
/// No process, stream, key or provider operation is implemented by this class. It invokes only
/// the original supplied ports, once each, and creates no retry, cleanup interval or manager.
/// Unknown outcomes hold this same provider/session; late task completion is not a settlement
/// route. Construction/entry/retention can fail: callers keep original custody throughout.
/// </remarks>
public sealed class SecretServiceCommand
{
    private readonly Func<CancellationToken, Task> _observationBudget;
    private readonly Action<Task>? _afterObservation;
    private bool _intakeClosed;
    private Task? _closeTask;
    public SecretServiceCommandReceipt? LastReceipt { get; private set; }
    public SecretServiceCommandReceipt? FirstFailureReceipt { get; private set; }
    public SecretServiceCommandFailure? HeldUnknown { get; private set; }

    public SecretServiceCommand() : this(token => Task.Delay(TimeSpan.FromSeconds(30), token)) { }
    internal SecretServiceCommand(Func<CancellationToken, Task> observationBudget,
        Action<Task>? afterObservation = null)
    {
        ArgumentNullException.ThrowIfNull(observationBudget); _observationBudget = observationBudget;
        _afterObservation = afterObservation; // Synthetic original-observation boundary only.
    }

    public void RequireAvailable()
    {
        if (HeldUnknown is { } held) ExceptionDispatchInfo.Capture(held).Throw();
        if (_intakeClosed) throw new ObjectDisposedException(nameof(SecretServiceCommand));
    }

    /// <summary>Closes intake and joins only the retained original graph, without a new budget/stop.</summary>
    /// <remarks>One sticky original close Task; a prior unknown outcome is never automatically cleared.</remarks>
    public Task CloseAsync()
    {
        _intakeClosed = true;
        if (_closeTask is not null) return _closeTask;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var receipt = LastReceipt;
        var actual = CloseCoreAsync(receipt, entered.Task);
        _closeTask = actual;
        if (receipt is not null) receipt.OriginalCloseTask = actual;
        entered.SetResult();
        return actual;
    }

    private async Task CloseCoreAsync(SecretServiceCommandReceipt? r, Task entered)
    {
        await entered.ConfigureAwait(false);
        if (r is null) return; // An actual empty close operation, not an invented child producer.
        if (r.OriginalCommandTask is { } command)
            try { await command.ConfigureAwait(false); } catch { /* Exact facts stay on the receipt. */ }
        // Each independently entered producer is joined even after an earlier original fault.
        if (r.OriginalInputTask is { } input && !r.InputReturnObserved)
        {
            try { await input.ConfigureAwait(false); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.InputReturn, input, error); }
            r.InputReturnObserved = true;
        }
        if (r.OriginalOutputTask is { } output && !r.OutputReturnObserved)
        {
            try { _ = await output.ConfigureAwait(false); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.OutputReturn, output, error); }
            r.OutputReturnObserved = true;
        }
        if (r.OriginalErrorTask is { } errorTask && !r.ErrorReturnObserved)
        {
            try { _ = await errorTask.ConfigureAwait(false); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.ErrorReturn, errorTask, error); }
            r.ErrorReturnObserved = true;
        }
        if (r.OriginalExitTask is { } exit && !r.ExitReturnObserved)
        {
            try { await exit.ConfigureAwait(false); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.ExitReturn, exit, error); }
            r.ExitReturnObserved = true;
        }
        if (r.GraphObservationTask is { IsCompleted: true } graph)
            try { await graph.ConfigureAwait(false); } catch { }
        r.OriginalGraphTerminal = r.OriginalOutputTask is { IsCompleted: true }
            && r.OriginalErrorTask is { IsCompleted: true } && r.OriginalExitTask is { IsCompleted: true }
            && (!r.InputEntered || r.OriginalInputTask is { IsCompleted: true });
        if (!r.ChildExitObserved) r.ChildExitObserved = ReadExitStatus(r) == true;
        if (!r.DisposeEntered && r.OriginalGraphTerminal && r.ChildExitObserved && r.InputCloseReturned)
        {
            r.DisposeEntered = true;
            try { r.OriginalPorts.Dispose(); r.DisposeReturned = true; }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.Dispose, r.OriginalPorts.ChildReceiver, error); }
        }
        if (r.FirstFailure is not null) FirstFailureReceipt ??= r;
        if (HeldUnknown is { } held) ExceptionDispatchInfo.Capture(held).Throw();
        if (!r.OriginalGraphTerminal || !r.ChildExitObserved || !r.InputCloseReturned || !r.DisposeReturned)
        {
            r.OutcomeUnknown = true; HeldUnknown = new SecretServiceCommandFailure(r); throw HeldUnknown;
        }
    }

    public Task<SecretServiceCommandResult> RunAsync(SecretServiceCommandKind kind,
        SecretServiceCommandChild originalChild, string? input)
    {
        RequireAvailable(); ArgumentNullException.ThrowIfNull(originalChild);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        var receipt = new SecretServiceCommandReceipt(kind, originalChild);
        LastReceipt = receipt;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actual = RunCoreAsync(receipt, input, entered.Task);
        receipt.OriginalCommandTask = actual; // Exact full producer before any borrowed port entry.
        entered.SetResult();
        return actual;
    }

    private async Task<SecretServiceCommandResult> RunCoreAsync(SecretServiceCommandReceipt r,
        string? input, Task entered)
    {
        await entered.ConfigureAwait(false);
        var child = r.OriginalPorts;
        using var budgetCancellation = new CancellationTokenSource();
        string? output = null;
        try
        {
            try { r.ObservationBudgetTask = _observationBudget(budgetCancellation.Token)
                    ?? throw new InvalidOperationException("The command observation budget returned no Task."); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.BudgetStart, _observationBudget, error); }
            try { r.OutputEntered = true; r.OriginalOutputTask = child.ReadOutput()
                    ?? throw new InvalidOperationException("The original output reader returned no Task."); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.OutputStart, child.OutputReceiver, error); }
            // The independently started sibling is retained even if the first reader failed.
            try { r.ErrorEntered = true; r.OriginalErrorTask = child.ReadError()
                    ?? throw new InvalidOperationException("The original error reader returned no Task."); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.ErrorStart, child.ErrorReceiver, error); }
            try { r.ExitEntered = true; r.OriginalExitTask = child.WaitForExit()
                    ?? throw new InvalidOperationException("The original exit observer returned no Task."); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.ExitStart, child.ChildReceiver, error); }

            if (input is not null && r.FirstFailure is null)
            {
                try { r.InputEntered = true; r.OriginalInputTask = child.WriteInput(input)
                        ?? throw new InvalidOperationException("The original input writer returned no Task."); }
                catch (Exception error) { r.Record(SecretServiceFailurePhase.InputStart, child.InputReceiver, error); }
            }
            input = null; // Drops this local reference, not erasure of an immutable string/producer.
            Task[] tasks = new Task?[] { r.OriginalInputTask, r.OriginalOutputTask,
                r.OriginalErrorTask, r.OriginalExitTask }.OfType<Task>().ToArray();
            r.GraphObservationTask = tasks.Length == 0 ? null : Task.WhenAll(tasks);
            while (true)
            {
                // Receive errors on each ORIGINAL Task as it becomes terminal; a failed reader
                // is not hidden behind WhenAll until a sibling hangs or the budget expires.
                output = await ObserveCompletedTasksAsync(r, output).ConfigureAwait(false);
                if (!r.InputEntered || r.InputReturnObserved || r.FirstFailure is not null)
                    CloseOriginalInputOnce(r);
                if (r.FirstFailure is not null || r.ObservationBudgetTask is null)
                    StopOriginalOnce(r);
                var pending = tasks.Where(task => !task.IsCompleted).ToArray();
                var budget = r.ObservationBudgetTask;
                if (pending.Length == 0 || budget is null) break;
                if (budget.IsCompleted)
                {
                    await RecordBudgetEndedAsync(r, budget).ConfigureAwait(false);
                    break;
                }
                var observation = Task.WhenAny(pending.Append(budget));
                r.LastObservationTask = observation;
                var winner = await observation.ConfigureAwait(false);
                r.LastObservationWinnerTask = winner;
                // The actual returned winner decides expiry. Later original completion must
                // not turn an already-selected budget into a successful command.
                if (ReferenceEquals(winner, budget))
                    await RecordBudgetEndedAsync(r, budget).ConfigureAwait(false);
                if (_afterObservation is { } report)
                    try { report(winner); }
                    catch (Exception error) { r.Record(SecretServiceFailurePhase.ObservationReporting, report, error); }
                if (ReferenceEquals(winner, budget)) break;
            }
            CloseOriginalInputOnce(r);
            if (r.FirstFailure is not null) StopOriginalOnce(r);
            // No second wait/deadline after stop. Receive only already-terminal originals;
            // pending tasks and the same original child remain in the held receipt.
            output = await ObserveCompletedTasksAsync(r, output).ConfigureAwait(false);
            if (r.GraphObservationTask is { IsCompleted: true } graph)
                try { await graph.ConfigureAwait(false); } catch { /* Originals observed separately. */ }
            r.OriginalGraphTerminal = r.OriginalOutputTask is { IsCompleted: true }
                && r.OriginalErrorTask is { IsCompleted: true } && r.OriginalExitTask is { IsCompleted: true }
                && (!r.InputEntered || r.OriginalInputTask is { IsCompleted: true });
            r.ChildExitObserved = ReadExitStatus(r) == true;
            if (r.OriginalGraphTerminal && r.ChildExitObserved && r.InputCloseReturned)
            {
                try { r.ReceivedExitCode = child.ExitCode(); r.ExitCodeObserved = true; }
                catch (Exception error) { r.Record(SecretServiceFailurePhase.ExitCode, child.ChildReceiver, error); }
                r.DisposeEntered = true;
                try { child.Dispose(); r.DisposeReturned = true; }
                catch (Exception error) { r.Record(SecretServiceFailurePhase.Dispose, child.ChildReceiver, error); }
            }
            r.OutcomeUnknown |= !r.OriginalGraphTerminal || !r.ChildExitObserved
                || !r.InputCloseReturned || !r.DisposeReturned;
        }
        catch (Exception error)
        {
            // Unexpected observation/setup failures cannot abandon the entered original graph.
            r.Record(SecretServiceFailurePhase.CommandObservation, r.OriginalCommandTask!, error);
            r.OutcomeUnknown = true;
            CloseOriginalInputOnce(r); StopOriginalOnce(r);
        }
        finally
        {
            input = null;
            // This cancels only the budget observer, never any original input/reader/exit Task.
            try { budgetCancellation.Cancel(); }
            catch (Exception error)
            { r.Record(SecretServiceFailurePhase.BudgetCancellation, budgetCancellation, error); r.OutcomeUnknown = true; }
        }
        if (r.FirstFailure is not null) FirstFailureReceipt ??= r;
        if (r.OutcomeUnknown || r.FailureHistoryIncomplete)
        {
            HeldUnknown = new SecretServiceCommandFailure(r);
            throw HeldUnknown;
        }
        if (r.FailureCount > 1) throw new SecretServiceCommandFailure(r);
        if (r.FirstFailure is { } first) ExceptionDispatchInfo.Capture(first).Throw();
        return new(r.ReceivedExitCode!.Value, output!);
    }

    private static async Task RecordBudgetEndedAsync(SecretServiceCommandReceipt r, Task budget)
    {
        if (r.BudgetExpired) return;
        r.BudgetExpired = true;
        Exception expired = new TimeoutException("The original Secret Service observation budget expired.");
        try { await budget.ConfigureAwait(false); }
        catch (Exception observationFailure) { expired = observationFailure; }
        r.Record(SecretServiceFailurePhase.ObservationBudget, budget, expired);
    }

    private static async Task<string?> ObserveCompletedTasksAsync(SecretServiceCommandReceipt r, string? output)
    {
        if (r.OriginalInputTask is { IsCompleted: true } input && !r.InputReturnObserved)
        {
            r.InputReturnObserved = true;
            try { await input.ConfigureAwait(false); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.InputReturn, input, error); }
        }
        if (r.OriginalOutputTask is { IsCompleted: true } stdout && !r.OutputReturnObserved)
        {
            r.OutputReturnObserved = true;
            try { output = await stdout.ConfigureAwait(false); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.OutputReturn, stdout, error); }
        }
        if (r.OriginalErrorTask is { IsCompleted: true } stderr && !r.ErrorReturnObserved)
        {
            r.ErrorReturnObserved = true;
            try { _ = await stderr.ConfigureAwait(false); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.ErrorReturn, stderr, error); }
        }
        if (r.OriginalExitTask is { IsCompleted: true } exit && !r.ExitReturnObserved)
        {
            r.ExitReturnObserved = true;
            try { await exit.ConfigureAwait(false); }
            catch (Exception error) { r.Record(SecretServiceFailurePhase.ExitReturn, exit, error); }
        }
        return output;
    }
    private static void CloseOriginalInputOnce(SecretServiceCommandReceipt r)
    {
        if (r.InputCloseEntered) return;
        r.InputCloseEntered = true;
        try { r.OriginalPorts.CloseInput(); r.InputCloseReturned = true; }
        catch (Exception error) { r.Record(SecretServiceFailurePhase.InputClose, r.OriginalPorts.InputReceiver, error); }
    }
    private static bool? ReadExitStatus(SecretServiceCommandReceipt r)
    {
        try { return r.OriginalPorts.HasExited(); }
        catch (Exception error) { r.Record(SecretServiceFailurePhase.ExitStatus, r.OriginalPorts.ChildReceiver, error); return null; }
    }
    private static void StopOriginalOnce(SecretServiceCommandReceipt r)
    {
        if (r.StopDecisionEntered) return;
        r.StopDecisionEntered = true;
        if (ReadExitStatus(r) != false) return;
        r.StopEntered = true;
        try { r.OriginalPorts.Stop(); r.StopReturned = true; }
        catch (Exception error) { r.Record(SecretServiceFailurePhase.Stop, r.OriginalPorts.ChildReceiver, error); }
    }
}
