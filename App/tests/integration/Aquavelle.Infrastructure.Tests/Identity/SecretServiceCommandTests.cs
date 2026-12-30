// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Infrastructure.Identity;

namespace Aquavelle.Infrastructure.Tests.Identity;

/// <summary>Synthetic ports only: no process, Secret Service provider, OS credential or native call.</summary>
public sealed class SecretServiceCommandTests
{
    [Theory]
    [InlineData(SecretServiceCommandKind.Lookup)]
    [InlineData(SecretServiceCommandKind.Store)]
    [InlineData(SecretServiceCommandKind.Clear)]
    public async Task Original_successful_graph_and_full_task_are_retained_once(SecretServiceCommandKind kind)
    {
        var child = new SyntheticChild(); child.Complete();
        var command = new SecretServiceCommand(child.Budget);
        var actual = command.RunAsync(kind, child.Ports, kind == SecretServiceCommandKind.Store ? "invented-input" : null);
        var result = await actual;
        var receipt = command.LastReceipt!;
        Assert.Same(actual, receipt.OriginalCommandTask); Assert.Equal(kind, receipt.Kind);
        Assert.Equal(new SecretServiceCommandResult(0, "invented-output"), result);
        AssertOriginalTasks(child, receipt, kind == SecretServiceCommandKind.Store);
        Assert.Equal(1, child.OutputCalls); Assert.Equal(1, child.ErrorCalls); Assert.Equal(1, child.ExitCalls);
        Assert.Equal(1, child.CloseCalls); Assert.Equal(0, child.StopCalls); Assert.Equal(1, child.DisposeCalls);
        Assert.Equal(1, child.BudgetCalls); Assert.Equal(0, receipt.FailureCount);
        Assert.True(receipt.OriginalGraphTerminal); Assert.True(receipt.DisposeReturned);
        Assert.False(receipt.OutcomeUnknown); Assert.Null(command.HeldUnknown);
    }

    [Fact]
    public async Task Failed_input_keeps_exact_FIRST_while_both_readers_and_exit_are_joined()
    {
        var child = new SyntheticChild(); var first = new IOException("synthetic-input");
        child.Input.SetException(first);
        var command = new SecretServiceCommand(child.Budget);
        var actual = command.RunAsync(SecretServiceCommandKind.Store, child.Ports, "invented-input");
        await child.Stopped.Task;
        Assert.False(actual.IsCompleted); Assert.Equal(0, child.DisposeCalls);
        child.Complete(includeInput: false);
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual));
        var receipt = command.LastReceipt!;
        Assert.Same(first, receipt.FirstFailure); Assert.Same(child.Input.Task, receipt.FirstFailureReceiver);
        AssertOriginalTasks(child, receipt, input: true);
        Assert.True(receipt.OutputReturnObserved); Assert.True(receipt.ErrorReturnObserved);
        Assert.True(receipt.ExitReturnObserved); Assert.Equal(1, child.StopCalls); Assert.Equal(1, child.DisposeCalls);
    }

    [Fact]
    public async Task First_reader_fault_is_received_before_budget_and_does_not_skip_sibling()
    {
        var child = new SyntheticChild(); var first = new IOException("synthetic-output");
        child.Output.SetException(first);
        var command = new SecretServiceCommand(child.Budget);
        var actual = command.RunAsync(SecretServiceCommandKind.Lookup, child.Ports, null);
        await child.Stopped.Task;
        Assert.False(actual.IsCompleted); Assert.Equal(1, child.ErrorCalls);
        child.Complete(includeOutput: false);
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual));
        Assert.Same(child.Output.Task, command.LastReceipt!.FirstFailureReceiver);
        Assert.True(command.LastReceipt.ErrorReturnObserved); Assert.False(command.LastReceipt.BudgetExpired);
        Assert.Equal(1, child.DisposeCalls);
    }

    [Fact]
    public async Task Independently_failed_readers_keep_exact_order_and_receivers()
    {
        var child = new SyntheticChild(); var first = new IOException("output-first");
        var second = new InvalidDataException("error-second"); child.Output.SetException(first);
        var command = new SecretServiceCommand(child.Budget);
        var actual = command.RunAsync(SecretServiceCommandKind.Lookup, child.Ports, null);
        await child.Stopped.Task; child.Error.SetException(second); child.MarkExited();
        var failure = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() => actual);
        Assert.Same(first, failure.InnerException); Assert.Equal(2, failure.Receipt.FailureCount);
        Assert.Same(first, failure.Receipt.GetFailure(0)); Assert.Same(second, failure.Receipt.GetFailure(1));
        Assert.Same(child.Output.Task, failure.Receipt.GetFailureReceiver(0));
        Assert.Same(child.Error.Task, failure.Receipt.GetFailureReceiver(1));
        Assert.True(failure.Receipt.OriginalGraphTerminal); Assert.Equal(1, child.DisposeCalls);
    }

    [Fact]
    public async Task Input_close_and_stop_failures_follow_primary_and_cannot_be_retried()
    {
        var child = new SyntheticChild(); var first = new IOException("input-first");
        var close = new IOException("close-second"); var stop = new IOException("stop-third");
        child.Input.SetException(first); child.CloseFailure = close; child.StopFailure = stop;
        var command = new SecretServiceCommand(child.Budget);
        var actual = command.RunAsync(SecretServiceCommandKind.Store, child.Ports, "invented-input");
        await child.Stopped.Task; child.Complete(includeInput: false);
        var failure = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() => actual);
        Assert.Same(failure, command.HeldUnknown); Assert.Same(first, failure.InnerException);
        Assert.Equal(3, failure.Receipt.FailureCount);
        Assert.Same(first, failure.Receipt.GetFailure(0)); Assert.Same(close, failure.Receipt.GetFailure(1));
        Assert.Same(stop, failure.Receipt.GetFailure(2));
        Assert.Same(child.InputReceiver, failure.Receipt.GetFailureReceiver(1));
        Assert.Same(child.ChildReceiver, failure.Receipt.GetFailureReceiver(2));
        Assert.Equal(1, child.CloseCalls); Assert.Equal(1, child.StopCalls); Assert.Equal(0, child.DisposeCalls);
        Assert.Same(failure, await Assert.ThrowsAsync<SecretServiceCommandFailure>(() => command.CloseAsync()));
        Assert.Equal(1, child.CloseCalls); Assert.Equal(1, child.StopCalls); Assert.Equal(0, child.DisposeCalls);
    }

    [Fact]
    public async Task Timeout_holds_exact_uncancelled_graph_and_excludes_another_command()
    {
        var child = new SyntheticChild(); var command = new SecretServiceCommand(child.Budget);
        var actual = command.RunAsync(SecretServiceCommandKind.Store, child.Ports, "invented-input");
        await child.InputStarted.Task; child.ExpireBudget();
        var failure = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() => actual);
        var receipt = failure.Receipt; AssertOriginalTasks(child, receipt, input: true);
        Assert.Same(actual, receipt.OriginalCommandTask); Assert.True(receipt.BudgetExpired);
        Assert.False(child.Input.Task.IsCompleted); Assert.False(child.Output.Task.IsCompleted);
        Assert.False(child.Error.Task.IsCompleted); Assert.False(child.Exit.Task.IsCompleted);
        Assert.Equal(1, child.CloseCalls); Assert.Equal(1, child.StopCalls); Assert.Equal(0, child.DisposeCalls);
        Assert.Equal(1, child.BudgetCalls); Assert.Same(failure, command.HeldUnknown);
        var later = new SyntheticChild();
        Assert.Same(failure, Assert.Throws<SecretServiceCommandFailure>(() =>
            { _ = command.RunAsync(SecretServiceCommandKind.Lookup, later.Ports, null); }));
        Assert.Equal(0, later.OutputCalls); Assert.Equal(0, later.ExitCalls);
        Assert.Same(receipt, command.LastReceipt);
    }

    [Fact]
    public async Task Timeout_stop_terminal_return_has_one_budget_and_one_disposal()
    {
        var child = new SyntheticChild(); child.OnStop = () => child.Complete();
        var command = new SecretServiceCommand(child.Budget);
        var actual = command.RunAsync(SecretServiceCommandKind.Store, child.Ports, "invented-input");
        await child.InputStarted.Task; child.ExpireBudget();
        var first = await Assert.ThrowsAsync<TimeoutException>(() => actual);
        var receipt = command.LastReceipt!;
        Assert.Same(first, receipt.FirstFailure); Assert.True(receipt.OriginalGraphTerminal);
        Assert.True(receipt.ChildExitObserved); Assert.True(receipt.DisposeReturned);
        Assert.Equal(1, child.BudgetCalls); Assert.Equal(1, child.StopCalls); Assert.Equal(1, child.DisposeCalls);
        AssertOriginalTasks(child, receipt, input: true); Assert.Null(command.HeldUnknown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actual_budget_winner_precedes_late_original_completion_and_reporting_fault(bool reportFails)
    {
        var child = new SyntheticChild(); var reportError = new IOException("invented-reporting-error");
        SecretServiceCommand? command = null; var reportingCalls = 0;
        Action<Task> report = winner =>
        {
            reportingCalls++;
            var received = command!.LastReceipt!;
            Assert.Same(child.BudgetSource.Task, winner);
            Assert.Same(winner, received.LastObservationWinnerTask);
            Assert.True(received.LastObservationTask!.IsCompletedSuccessfully);
            Assert.Same(winner, received.LastObservationTask.Result);
            Assert.True(received.BudgetExpired);
            Assert.IsType<TimeoutException>(received.FirstFailure);
            Assert.Same(winner, received.FirstFailureReceiver);
            Assert.False(child.Input.Task.IsCompleted); Assert.False(child.Output.Task.IsCompleted);
            Assert.False(child.Error.Task.IsCompleted); Assert.False(child.Exit.Task.IsCompleted);
            child.Complete(); // Originals finish after the ACTUAL budget selection, before the next snapshot.
            if (reportFails) throw reportError;
        };
        command = new SecretServiceCommand(child.Budget, report);
        var actual = command.RunAsync(SecretServiceCommandKind.Store, child.Ports, "invented-input");
        await child.InputStarted.Task;
        // All originals remain pending until the real WhenAny observer is published.
        while (command.LastReceipt!.LastObservationTask is null) await Task.Yield();
        var observation = command.LastReceipt.LastObservationTask;
        Assert.False(observation.IsCompleted); child.ExpireBudget();
        var error = await Record.ExceptionAsync(() => actual);
        var receipt = command.LastReceipt!;
        if (reportFails)
        {
            var failure = Assert.IsType<SecretServiceCommandFailure>(error);
            Assert.Same(receipt, failure.Receipt); Assert.Same(receipt.FirstFailure, failure.InnerException);
            Assert.Equal(2, receipt.FailureCount);
            Assert.Same(reportError, receipt.GetFailure(1)); Assert.Same(report, receipt.GetFailureReceiver(1));
            Assert.Equal(SecretServiceFailurePhase.ObservationReporting, receipt.GetFailurePhase(1));
        }
        else
        {
            Assert.Same(receipt.FirstFailure, Assert.IsType<TimeoutException>(error));
            Assert.Equal(1, receipt.FailureCount);
        }
        Assert.Equal(SecretServiceFailurePhase.ObservationBudget, receipt.GetFailurePhase(0));
        Assert.True(receipt.BudgetExpired); Assert.Same(child.BudgetSource.Task, receipt.GetFailureReceiver(0));
        Assert.Same(observation, receipt.LastObservationTask);
        Assert.Same(child.BudgetSource.Task, receipt.LastObservationWinnerTask);
        Assert.Same(actual, receipt.OriginalCommandTask); AssertOriginalTasks(child, receipt, input: true);
        Assert.True(receipt.InputReturnObserved); Assert.True(receipt.OutputReturnObserved);
        Assert.True(receipt.ErrorReturnObserved); Assert.True(receipt.ExitReturnObserved);
        Assert.True(receipt.OriginalGraphTerminal); Assert.True(receipt.ChildExitObserved);
        Assert.True(receipt.DisposeReturned); Assert.False(receipt.OutcomeUnknown); Assert.Null(command.HeldUnknown);
        Assert.Equal(1, reportingCalls); Assert.Equal(1, child.BudgetCalls);
        Assert.Equal(1, child.InputCalls); Assert.Equal(1, child.OutputCalls);
        Assert.Equal(1, child.ErrorCalls); Assert.Equal(1, child.ExitCalls);
        Assert.Equal(1, child.CloseCalls); Assert.Equal(0, child.StopCalls); Assert.Equal(1, child.DisposeCalls);
    }

    [Fact]
    public async Task An_exited_child_with_pending_original_readers_is_not_disposed()
    {
        var child = new SyntheticChild(); child.MarkExited();
        var command = new SecretServiceCommand(child.Budget);
        var actual = command.RunAsync(SecretServiceCommandKind.Lookup, child.Ports, null);
        await child.Started.Task; child.ExpireBudget();
        var failure = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() => actual);
        Assert.True(failure.Receipt.ChildExitObserved); Assert.False(failure.Receipt.OriginalGraphTerminal);
        Assert.Same(child.Output.Task, failure.Receipt.OriginalOutputTask);
        Assert.Same(child.Error.Task, failure.Receipt.OriginalErrorTask);
        Assert.Equal(0, child.StopCalls); Assert.Equal(0, child.DisposeCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Synchronous_reader_failure_keeps_absent_task_and_original_receiver(bool output)
    {
        var child = new SyntheticChild(); child.Complete(); var first = new IOException("synthetic-start");
        if (output) child.OutputStartFailure = first; else child.ErrorStartFailure = first;
        var command = new SecretServiceCommand(child.Budget);
        var failure = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() =>
            command.RunAsync(SecretServiceCommandKind.Lookup, child.Ports, null));
        Assert.Same(first, failure.Receipt.FirstFailure);
        Assert.Same(output ? child.OutputReceiver : child.ErrorReceiver, failure.Receipt.FirstFailureReceiver);
        if (output) Assert.Null(failure.Receipt.OriginalOutputTask); else Assert.Null(failure.Receipt.OriginalErrorTask);
        Assert.Equal(1, child.OutputCalls); Assert.Equal(1, child.ErrorCalls); Assert.Equal(1, child.ExitCalls);
        Assert.False(failure.Receipt.OriginalGraphTerminal); Assert.Equal(0, child.DisposeCalls);
    }

    [Fact]
    public async Task Synchronous_input_failure_does_not_acquire_a_later_or_completed_task()
    {
        var child = new SyntheticChild(); child.Complete(); var first = new IOException("input-start");
        child.InputStartFailure = first;
        var command = new SecretServiceCommand(child.Budget);
        var failure = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() =>
            command.RunAsync(SecretServiceCommandKind.Store, child.Ports, "invented-input"));
        Assert.True(failure.Receipt.InputEntered); Assert.Null(failure.Receipt.OriginalInputTask);
        Assert.Same(first, failure.InnerException); Assert.Same(child.InputReceiver, failure.Receipt.FirstFailureReceiver);
        Assert.Equal(1, child.InputCalls); Assert.Equal(0, child.DisposeCalls);
        Assert.False(failure.Receipt.OriginalGraphTerminal);
    }

    [Fact]
    public async Task Synchronous_exit_failure_retains_both_original_readers_without_exit_substitute()
    {
        var child = new SyntheticChild(); child.Complete(); var first = new IOException("exit-start");
        child.ExitStartFailure = first; var command = new SecretServiceCommand(child.Budget);
        var failure = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() =>
            command.RunAsync(SecretServiceCommandKind.Lookup, child.Ports, null));
        Assert.Null(failure.Receipt.OriginalExitTask); Assert.Same(first, failure.InnerException);
        Assert.Same(child.ChildReceiver, failure.Receipt.FirstFailureReceiver);
        Assert.True(failure.Receipt.OutputReturnObserved); Assert.True(failure.Receipt.ErrorReturnObserved);
        Assert.Equal(0, child.DisposeCalls);
    }

    [Fact]
    public async Task Budget_setup_failure_keeps_child_and_started_tasks_without_another_budget()
    {
        var child = new SyntheticChild(); var first = new IOException("budget-start");
        child.BudgetStartFailure = first; var command = new SecretServiceCommand(child.Budget);
        var failure = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() =>
            command.RunAsync(SecretServiceCommandKind.Lookup, child.Ports, null));
        Assert.Same(first, failure.InnerException); Assert.Null(failure.Receipt.ObservationBudgetTask);
        AssertOriginalTasks(child, failure.Receipt, input: false);
        Assert.Equal(1, child.BudgetCalls); Assert.Equal(1, child.CloseCalls);
        Assert.Equal(1, child.StopCalls); Assert.Equal(0, child.DisposeCalls);
    }

    [Fact]
    public async Task Faulted_budget_task_keeps_its_exact_error_instead_of_a_timeout_replacement()
    {
        var child = new SyntheticChild(); var first = new IOException("budget-observer");
        child.BudgetSource.SetException(first); var command = new SecretServiceCommand(child.Budget);
        var failure = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() =>
            command.RunAsync(SecretServiceCommandKind.Lookup, child.Ports, null));
        Assert.Same(first, failure.InnerException); Assert.Same(child.BudgetSource.Task, failure.Receipt.FirstFailureReceiver);
        Assert.True(failure.Receipt.BudgetExpired); Assert.Equal(1, child.BudgetCalls);
    }

    [Fact]
    public async Task Disposal_failure_is_sticky_and_same_original_disposal_is_never_retried()
    {
        var child = new SyntheticChild(); child.Complete(); var first = new IOException("dispose-original");
        child.DisposeFailure = first; var command = new SecretServiceCommand(child.Budget);
        var failure = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() =>
            command.RunAsync(SecretServiceCommandKind.Lookup, child.Ports, null));
        Assert.Same(first, failure.InnerException); Assert.True(failure.Receipt.DisposeEntered);
        Assert.False(failure.Receipt.DisposeReturned); Assert.Same(child.ChildReceiver, failure.Receipt.FirstFailureReceiver);
        var close = command.CloseAsync(); Assert.Same(close, command.CloseAsync());
        Assert.Same(failure, await Assert.ThrowsAsync<SecretServiceCommandFailure>(() => close));
        Assert.Equal(1, child.DisposeCalls); Assert.Equal(0, child.StopCalls); Assert.Equal(1, child.BudgetCalls);
    }

    [Fact]
    public async Task Close_joins_late_original_tasks_and_keeps_unknown_result_sticky()
    {
        var child = new SyntheticChild(); var command = new SecretServiceCommand(child.Budget);
        var actual = command.RunAsync(SecretServiceCommandKind.Store, child.Ports, "invented-input");
        await child.InputStarted.Task; child.ExpireBudget();
        var held = await Assert.ThrowsAsync<SecretServiceCommandFailure>(() => actual);
        var close = command.CloseAsync(); Assert.Same(close, command.CloseAsync());
        Assert.Same(close, held.Receipt.OriginalCloseTask); Assert.False(close.IsCompleted);
        child.Input.SetResult(); child.Output.SetException(new IOException("late-output"));
        Assert.False(close.IsCompleted); child.Error.SetResult("invented-error"); child.MarkExited();
        Assert.Same(held, await Assert.ThrowsAsync<SecretServiceCommandFailure>(() => close));
        Assert.True(held.Receipt.OutputReturnObserved); Assert.True(held.Receipt.ErrorReturnObserved);
        Assert.True(held.Receipt.ExitReturnObserved); Assert.True(held.Receipt.OriginalGraphTerminal);
        Assert.Equal(1, child.DisposeCalls); Assert.Equal(1, child.StopCalls); Assert.Equal(1, child.CloseCalls);
        Assert.Equal(1, child.BudgetCalls); Assert.Same(held, command.HeldUnknown);
    }

    [Fact]
    public async Task Accepted_close_excludes_later_commands_and_reuses_its_real_full_task()
    {
        var child = new SyntheticChild(); var command = new SecretServiceCommand(child.Budget);
        var actual = command.RunAsync(SecretServiceCommandKind.Lookup, child.Ports, null);
        await child.Started.Task;
        var close = command.CloseAsync(); Assert.Same(close, command.CloseAsync());
        Assert.Throws<ObjectDisposedException>(() => command.RequireAvailable());
        var later = new SyntheticChild();
        Assert.Throws<ObjectDisposedException>(() => { _ = command.RunAsync(SecretServiceCommandKind.Lookup, later.Ports, null); });
        Assert.Equal(0, later.OutputCalls); Assert.False(close.IsCompleted);
        child.Complete(); await actual; await close;
        Assert.Same(close, command.LastReceipt!.OriginalCloseTask); Assert.Equal(1, child.DisposeCalls);
        Assert.Equal(1, child.BudgetCalls); Assert.Equal(0, child.StopCalls);
    }

    [Fact]
    public async Task Repeated_terminal_failures_retain_only_FIRST_and_latest_receipts()
    {
        var command = new SecretServiceCommand(token =>
        {
            var budget = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() => budget.TrySetCanceled(token)); return budget.Task;
        });
        SecretServiceCommandReceipt? firstReceipt = null;
        for (var i = 0; i < 32; i++)
        {
            var child = new SyntheticChild(); child.Complete();
            var error = new IOException("invented-error-" + i); child.OutputStartFailure = null;
            // A genuinely returned faulted reader Task, with all original siblings terminal.
            child.ReturnedOutputOverride = Task.FromException<string>(error);
            Assert.Same(error, await Assert.ThrowsAsync<IOException>(() =>
                command.RunAsync(SecretServiceCommandKind.Lookup, child.Ports, null)));
            firstReceipt ??= command.LastReceipt;
            Assert.Same(firstReceipt, command.FirstFailureReceipt);
            Assert.Same(child.ReturnedOutputOverride, command.LastReceipt!.OriginalOutputTask);
            Assert.Equal(1, command.LastReceipt.FailureCount); Assert.Equal(1, child.DisposeCalls);
        }
        Assert.NotSame(firstReceipt, command.LastReceipt); Assert.Null(command.HeldUnknown);
    }

    [Fact]
    public void Receipt_has_no_plaintext_input_output_or_credential_value_slots()
    {
        Assert.DoesNotContain(typeof(SecretServiceCommandReceipt).GetProperties(), property => property.PropertyType == typeof(string));
        Assert.DoesNotContain(typeof(SecretServiceCommandReceipt).GetFields(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic),
            field => field.FieldType == typeof(string) || field.FieldType == typeof(byte[]));
        // Retained Tasks/receivers/errors still may hold private state: this is not erasure/export permission.
    }

    private static void AssertOriginalTasks(SyntheticChild child, SecretServiceCommandReceipt receipt, bool input)
    {
        Assert.Same(child.ChildReceiver, receipt.OriginalPorts.ChildReceiver);
        Assert.Same(child.Output.Task, receipt.OriginalOutputTask); Assert.Same(child.Error.Task, receipt.OriginalErrorTask);
        Assert.Same(child.Exit.Task, receipt.OriginalExitTask);
        if (input) Assert.Same(child.Input.Task, receipt.OriginalInputTask); else Assert.Null(receipt.OriginalInputTask);
    }

    private sealed class SyntheticChild
    {
        public readonly object ChildReceiver = new();
        public readonly object InputReceiver = new();
        public readonly object OutputReceiver = new();
        public readonly object ErrorReceiver = new();
        public readonly TaskCompletionSource<string> Output = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<string> Error = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Input = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource BudgetSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource InputStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Exception? OutputStartFailure, ErrorStartFailure, ExitStartFailure, InputStartFailure;
        public Exception? CloseFailure, StopFailure, DisposeFailure, BudgetStartFailure;
        public Task<string>? ReturnedOutputOverride;
        public Action? OnStop;
        public bool Exited;
        public int OutputCalls, ErrorCalls, ExitCalls, InputCalls, CloseCalls, StopCalls, DisposeCalls, BudgetCalls;
        private SecretServiceCommandChild? _ports;
        public SecretServiceCommandChild Ports => _ports ??= new(ChildReceiver, InputReceiver, OutputReceiver, ErrorReceiver,
            () => { OutputCalls++; if (OutputStartFailure is { } e) throw e; return ReturnedOutputOverride ?? Output.Task; },
            () => { ErrorCalls++; if (ErrorStartFailure is { } e) throw e; return Error.Task; },
            () => { ExitCalls++; Started.TrySetResult(); if (ExitStartFailure is { } e) throw e; return Exit.Task; },
            _ => { InputCalls++; InputStarted.TrySetResult(); if (InputStartFailure is { } e) throw e; return Input.Task; },
            () => { CloseCalls++; if (CloseFailure is { } e) throw e; },
            () => Exited, () => 0,
            () => { StopCalls++; Stopped.TrySetResult(); OnStop?.Invoke(); if (StopFailure is { } e) throw e; },
            () => { DisposeCalls++; if (DisposeFailure is { } e) throw e; });
        public Task Budget(CancellationToken token)
        {
            BudgetCalls++; if (BudgetStartFailure is { } error) throw error;
            token.Register(() => BudgetSource.TrySetCanceled(token)); return BudgetSource.Task;
        }
        public void ExpireBudget() => BudgetSource.TrySetResult();
        public void MarkExited() { Exited = true; Exit.TrySetResult(); }
        public void Complete(bool includeInput = true, bool includeOutput = true)
        {
            if (includeInput) Input.TrySetResult(); if (includeOutput) Output.TrySetResult("invented-output");
            Error.TrySetResult("invented-error"); MarkExited();
        }
    }
}
