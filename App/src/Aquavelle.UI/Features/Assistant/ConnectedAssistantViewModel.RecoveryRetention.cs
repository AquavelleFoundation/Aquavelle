// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Features.Assistant;

public partial class ConnectedAssistantViewModel
{
    // Common session admission funds these original receivers, including displaced unknown runs.
    private readonly List<AssistantSubmission> _assistantCustody = new(16);
    private readonly List<FormRecoverySession<ConnectedAssistantRawForm>.CaptureAdmission> _assistantAdmissions = new(16);
    internal IReadOnlyList<AssistantSubmission> AssistantCustody => _assistantCustody.AsReadOnly();
    private object? _runSubmissionIdentity;

    private void PublishAssistantCapacityFeedback()
    {
        var feedback = CaptureRead(nameof(Status));
        if (!FormRecovery.TryGetOwnedInputStamp(out var raw)) return;
        var editor = _editorGeneration; var actor = _actorPublicationRevision; var input = _inputRevision;
        var client = Session.Client; var profile = Session.CurrentProfile; var account = Session.Account;
        bool Current() => feedback.Current && !IsDisposed && !_rawInputClosed && !IsBusy && FormRecovery.TryGetOwnedInputStamp(out var current) && ReferenceEquals(raw, current)
            && editor == _editorGeneration && actor == _actorPublicationRevision && input == _inputRevision
            && ReferenceEquals(client, Session.Client) && ReferenceEquals(profile, Session.CurrentProfile)
            && ReferenceEquals(account, Session.Account);
        TryPublishStatus(feedback.Publication, AppText.Get("ui.assistant.custody.full"), Current,
            () => feedback.NotifyBackingChanging(nameof(Status)));
    }

    private AssistantSubmission? CaptureBoundedAssistantSubmission(bool integration, out bool capacityRefused)
    {
        capacityRefused = false;
        Exception? rawCopyFailure = null;
        try
        {
            if (!CaptureRawInput())
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(FormCaptureFailure!).Throw();
        }
        catch (Exception error)
        { rawCopyFailure = error; FormCaptureFailure = error; FirstFormCaptureFailure ??= error; }
        if (!FormRecovery.TryAdmitSubmission(out var admission)) { capacityRefused = true; return null; }
        _assistantAdmissions.Add(admission!); // Retain ticket before marking or exposing an original constructor.
        AssistantSubmission? operation = null;
        try
        {
            FormRecovery.BeginReceiverConstruction(admission!);
            operation = new AssistantSubmission(this, integration, LastAssistantSubmission);
            _assistantCustody.Add(operation); // Original receiver before fallible common capture/reporting.
            operation.CaptureAdmission = admission;
            LastAssistantSubmission = operation;
            if (!integration) { LastRunSubmission = operation; _runSubmissionIdentity = operation.RunIdentity; }
            if (rawCopyFailure is not null)
            {
                // Preserve the original rejected copy and genuine returned receiver/Core Task path.
                // The ticket is charged, but no stale input is consumed into a submitted frame.
                operation.CaptureFailure = rawCopyFailure;
                try { FormRecovery.RecordConstructionFailure(admission!, operation, rawCopyFailure); }
                catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
                return operation;
            }
            operation.Frame = FormRecovery.CaptureSubmission(admission!, operation);
            _assistantAdmissions.Remove(admission!); // Consumed by this actual common frame, not released capacity.
            if (!integration) operation.ExternalSearches = CaptureExternalChoices();
            var facts = FormRecovery.PrepareReturnFacts(operation.Frame, integration ? 3 : 5);
            operation.RequiredReturns = facts;
            FormRecovery.RegisterRequiredReturn(facts, 0, operation, FormRecoveryReturnKind.ActualTask);
            FormRecovery.RegisterRequiredReturn(facts, 1, this, FormRecoveryReturnKind.ActualTask);
            if (integration)
                FormRecovery.RegisterOptionalReturn(facts, 2, (object?)operation.OriginalClient ?? this, FormRecoveryReturnKind.ActualTask);
            else
            {
                // Declared before producer entry; every real send/persistence call still begins its slot.
                FormRecovery.RegisterOptionalReturn(facts, 2, (object?)operation.OriginalClient ?? this, FormRecoveryReturnKind.ActualTask);
                var persistence = (object?)operation.OriginalPersistenceReceiver ?? this;
                FormRecovery.RegisterOptionalReturn(facts, 3, persistence, FormRecoveryReturnKind.ActualTask);
                FormRecovery.RegisterOptionalReturn(facts, 4, persistence, FormRecoveryReturnKind.ActualTask);
            }
            return operation;
        }
        catch (Exception error)
        {
            FormCaptureFailure = error; FirstFormCaptureFailure ??= error;
            if (operation is not null)
            {
                operation.CaptureFailure = error;
                if (operation.Frame is not null) RecordSubmissionFailure(operation, FormRecovery, error);
            }
            if (operation?.Frame is null)
            {
                // Actual ticket/receiver/FIRST remain rooted; no original producer or returned frame is invented.
                try { FormRecovery.RecordConstructionFailure(admission!, (object?)operation ?? this, error); }
                catch (Exception bookkeeping)
                {
                    if (operation is not null) RecordBookkeepingFailure(operation, bookkeeping);
                    else FormBookkeepingFailure ??= bookkeeping;
                }
            }
            return operation;
        }
    }

    // Successful synchronous projection ends the actual raw reads and returns/clears the
    // captured child borrow before subsequent observer callbacks or asynchronous suspension.
    // Failed borrows remain on the original operation until the narrow original known-reader
    // final-use/error ACK below. Unreceived/unknown reads and their actual Tasks/failures stay held.
    private void ReadAssistantInputOnce(AssistantSubmission operation, bool needsRecovery)
    {
        operation.InputReaderEntered = true; // Actual invocation, distinct from the no-reader local branches.
        if (!ReferenceEquals(operation.OriginalOwner, this) || !SameOriginalEditor(operation))
            throw new OperationCanceledException(operation.OriginalToken);
        if (operation.InputReadReturned || operation.InputReadBorrow is not null || operation.InputReadKnownFailedReturned)
            throw new InvalidOperationException("The original assistant input reader is once-only.");
        if (!FormRecovery.TryBorrowCapturedSnapshot(operation.Frame!, this, operation, out var borrow))
            throw new InvalidOperationException("The exact original assistant capture is unavailable.");
        operation.InputReadBorrow = borrow; // Received original cell before the first fallible snapshot getter.
        try
        {
            CopyAssistantInput(borrow.Snapshot.ImmutablePayload.ImmutableRawInput, operation, needsRecovery);
            // The synchronous copier has returned; every source-owned raw/snapshot use has ended.
            // Request DTOs retain only copied value graphs, never this capture or its history.
            if (!FormRecovery.TryReturnSnapshotBorrow(borrow, this, operation))
                throw new InvalidOperationException("The original assistant input reader remains held.");
            operation.InputReadReturned = true;
            operation.InputReadBorrow = null;
        }
        catch (Exception error)
        {
            operation.InputReadFailure ??= error;
            // No failed/unknown final-use is acknowledged automatically and no capacity is refunded.
            try { FormRecovery.RecordSnapshotBorrowFailure(borrow, operation, error); }
            catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
            throw; // The actual request caller retains/reports this original failure in its existing order.
        }
    }
    private static void CopyAssistantInput(ConnectedAssistantRawForm raw, AssistantSubmission operation,
        bool needsRecovery)
    {
        if (operation.IsIntegration)
        {
            var capability = raw.IntegrationKind switch
            { "home-assistant" => "home-assistant.service", "mqtt" => "mqtt.command", _ => null };
            if (capability is null)
            { operation.InputRefusalKey = "ui.select.a.supported.integration.kind"; return; }
            string[] entities;
            var nullEntities = raw.AllowedEntities is null;
            try { entities = raw.AllowedEntities!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); }
            catch (Exception error)
            {
                if (nullEntities)
                {
                    operation.LocalFailureStage = AssistantLocalFailureStage.NullIntegrationEntitiesSplit;
                    operation.LocalFailure = error; // This exact supported-kind/null operand call, not an exception-type classifier.
                }
                throw;
            }
            finally { if (nullEntities) operation.LocalNullSplitCallEnded = true; }
            operation.ParsedIntegrationInput = new(raw.IntegrationKind!, raw.IntegrationName!, entities, [capability]);
            return;
        }
        if (raw.Provider is not { Available: true } provider)
        { operation.InputRefusalKey = "ui.assistant.provider.profile.unavailable"; return; }
        if (needsRecovery)
        { operation.InputRefusalKey = "ui.assistant.recovery.required"; return; }
        if (string.IsNullOrWhiteSpace(raw.Prompt))
        { operation.InputRefusalKey = "ui.enter.a.question.or.planning.request"; return; }
        if (raw.Media.Count > 0 && !provider.SupportsImages)
        { operation.InputRefusalKey = "ui.image.transmission.is.unavailable.under.the.current.provider.or.family"; return; }
        if (!CompleteRecipients(provider.Recipients))
        { operation.InputRefusalKey = "ui.assistant.recipients.refresh"; return; }
        operation.ParsedRunInput = new(provider.Id!, raw.Prompt!, raw.ConversationId,
            raw.Media.Select(static item => item.Id).ToArray(), raw.Language!)
        {
            ReviewedRecipients = provider.Recipients! with { },
            ReviewedExternalSearches = operation.ExternalSearches.Select(static item => item with { }).ToArray()
        };
    }

    private void BeginAssistantRequired(AssistantSubmission operation, int index)
    {
        if (operation.RequiredReturns is not { } facts) return;
        try { FormRecovery.BeginRequiredReturn(facts, index); }
        catch (Exception error) { RecordBookkeepingFailure(operation, error); throw; }
    }
    private void RetainAssistantRequired(AssistantSubmission operation, int index, Task original)
    {
        if (operation.RequiredReturns is not { } facts) return;
        // Callers retain their actual returned Task first and still join it if bookkeeping fails.
        try { FormRecovery.RetainRequiredTask(facts, index, original); }
        catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); }
    }

    private void RetireCompletedAssistantSubmissions()
    {
        for (var index = 0; index < _assistantCustody.Count; index++)
        {
            var operation = _assistantCustody[index];
            if (TryRetireLocalValidation(operation) || TryRetireAdditionalLocalOutcome(operation))
            { _assistantCustody.RemoveAt(index--); continue; }
            if (!operation.InputReadReturned || operation.InputReadBorrow is not null ||
                operation.CaptureFailure is not null || operation.FirstFailure is not null ||
                operation.BookkeepingFailure is not null || !operation.SendReturnObserved ||
                operation.ActualReturnedDto is not { } returned || operation.OutcomeAcknowledgement is not { } acknowledgement ||
                operation.RequiredReturns is not { } facts || operation.Frame is not { } frame ||
                operation.ActualFullTask is not { IsCompletedSuccessfully: true } full ||
                operation.OriginalProducerTask is not { IsCompletedSuccessfully: true } producer ||
                operation.OriginalRequestTask is not { IsCompletedSuccessfully: true } request ||
                operation.OriginalSendTask is not { IsCompletedSuccessfully: true } send) continue;
            if (!operation.IsIntegration && (!operation.KnownRunAdopted || !operation.TerminalObserved ||
                operation.TerminalReceipt is not { Status: "completed" or "failed" or "cancelled" } ||
                !ReferenceEquals(operation.TerminalReceipt, acknowledgement) ||
                operation.OriginalPersistenceTasks.Count != 2 || operation.PersistenceCallsEntered != 2 ||
                operation.OriginalPersistenceTasks.Any(task => !task.IsCompletedSuccessfully))) continue;
            try
            {
                // Rejoin only terminal original Tasks; no completion flag alone supplies a return/ACK.
                full.GetAwaiter().GetResult(); producer.GetAwaiter().GetResult(); request.GetAwaiter().GetResult();
                var actual = operation.IsIntegration
                    ? (object)((Task<ConnectorInstance>)send).GetAwaiter().GetResult()
                    : ((Task<AssistantRunDto>)send).GetAwaiter().GetResult();
                if (!ReferenceEquals(actual, returned)) continue;
                if (!FormRecovery.ObserveRequiredReturn(facts, 0, null) ||
                    !FormRecovery.ObserveRequiredReturn(facts, 1, null) ||
                    !FormRecovery.ObserveRequiredReturn(facts, 2, returned)) continue;
                if (!operation.IsIntegration)
                {
                    for (var slot = 0; slot < 2; slot++)
                    {
                        operation.OriginalPersistenceTasks[slot].GetAwaiter().GetResult();
                        if (!FormRecovery.ObserveRequiredReturn(facts, 3 + slot, null)) break;
                    }
                }
                if (!FormRecovery.ObserveFullReturn(facts, full) ||
                    !FormRecovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                        returned, acknowledgement, null, Array.Empty<FormRecoveryFailure>(), out var preparation)) continue;
                if (CommitPreparedAssistantRetirement(operation, frame, preparation!))
                    _assistantCustody.RemoveAt(index--);
            }
            catch (Exception bookkeeping)
            { RecordBookkeepingFailure(operation, bookkeeping); }
        }
    }
    // This source owner adopts only a genuine successful local-validation body return.
    // Neither optional non-entry nor an input refusal key supplies that outcome or ACK alone.
    private bool LocalValidationEligible(AssistantSubmission operation) =>
        ReferenceEquals(operation.OriginalOwner, this) && !operation.IsIntegration && SameOriginalEditor(operation)
        && operation.InputReadReturned && operation.InputReadBorrow is null
        && operation.CaptureFailure is null && operation.FirstFailure is null && operation.BookkeepingFailure is null
        && operation.LocalValidationBodyReturn is { } verdict && ReferenceEquals(verdict.RunIdentity, operation.RunIdentity)
        && operation.InputRefusalKey == verdict.RefusalKey && operation.ParsedRunInput is null
        && operation.ParsedIntegrationInput is null && !operation.CreationAttempted && !operation.SendReturnObserved
        && operation.OriginalSendTask is null && operation.ActualReturnedDto is null && operation.OutcomeAcknowledgement is null
        && operation.PersistenceCallsEntered == 0 && operation.OriginalPersistenceTasks.Count == 0
        && operation.CurrentPersistenceTask is null && operation.OriginalRunReceiver is null && operation.OriginalEvents is null
        && !operation.KnownRunAdopted && !operation.TerminalObserved && operation.TerminalReceipt is null;

    private bool TryRetireLocalValidation(AssistantSubmission operation)
    {
        if (!LocalValidationEligible(operation) || operation.Frame is not { } frame || operation.RequiredReturns is not { } facts
            || operation.ActualFullTask is not { IsCompletedSuccessfully: true } full
            || operation.OriginalProducerTask is not { IsCompletedSuccessfully: true } producer
            || operation.OriginalRequestTask is not Task<IAssistantLocalRequestOutcome?> { IsCompletedSuccessfully: true } request
            || operation.OriginalBodyTask is not Task<AssistantLocalValidationVerdict?> { IsCompletedSuccessfully: true } body) return false;
        try
        {
            // Called only on the next original submission, outside the prior full/producer/callback graph.
            full.GetAwaiter().GetResult(); producer.GetAwaiter().GetResult();
            var returned = request.GetAwaiter().GetResult() as AssistantLocalValidationVerdict;
            var originalBodyReturn = body.GetAwaiter().GetResult();
            if (returned is null || !ReferenceEquals(returned, originalBodyReturn)
                || !ReferenceEquals(returned, operation.LocalValidationBodyReturn)
                || !ReferenceEquals(returned, operation.LocalRequestReturn) || !LocalValidationEligible(operation)) return false;
            if (!FormRecovery.ObserveRequiredReturn(facts, 0, null) || !FormRecovery.ObserveRequiredReturn(facts, 1, returned)
                || !FormRecovery.ObserveFullReturn(facts, full)
                || !FormRecovery.TrySealOptionalAdmissionAfterFullReturn(facts, this, out var closure)) return false;
            operation.LocalOptionalClosure = closure;
            for (var index = 0; index < 3; index++)
            {
                if (!FormRecovery.TryGetProvedOptionalNonEntry(facts, closure, index + 2, out var witness)) return false;
                operation.LocalNonEntryWitnesses[index] = witness;
            }
            if (!LocalValidationEligible(operation) || operation.LocalValidationAcknowledgement is { } priorAcknowledgement
                && !ReferenceEquals(priorAcknowledgement, returned)) return false;
            FormRecovery.ObserveActionReturn(frame, returned); // Actual typed local return; sent DTO path is never overwritten.
            operation.LocalValidationAcknowledgement = returned; // Exact same-owner returned verdict adopted after full joins/non-entry.
            if (!ReferenceEquals(operation.LocalValidationAcknowledgement, returned)
                || !FormRecovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                    returned, operation.LocalValidationAcknowledgement, null, Array.Empty<FormRecoveryFailure>(), out var preparation)
                || !LocalValidationEligible(operation)) return false;
            return CommitPreparedAssistantRetirement(operation, frame, preparation!);
        }
        catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); return false; }
    }

    private bool NoLocalAskActivity(AssistantSubmission operation) =>
        ReferenceEquals(operation.OriginalOwner, this) && SameSubmissionIdentity(operation) && !_rawInputClosed
        && operation.CaptureFailure is null && operation.BookkeepingFailure is null && FormDiagnosticFailure is null
        && operation.LocalValidationBodyReturn is null && !operation.CreationAttempted && !operation.SendReturnObserved
        && operation.OriginalSendTask is null && operation.ActualReturnedDto is null && operation.OutcomeAcknowledgement is null
        && operation.PersistenceCallsEntered == 0 && operation.OriginalPersistenceTasks.Count == 0
        && operation.CurrentPersistenceTask is null && operation.OriginalRunReceiver is null && operation.OriginalEvents is null
        && !operation.KnownRunAdopted && !operation.TerminalObserved && operation.TerminalReceipt is null
        && operation.ParsedRunInput is null && operation.ParsedIntegrationInput is null;

    private bool LocalRefusalEligible(AssistantSubmission operation, AssistantLocalRefusalVerdict verdict)
    {
        if (!NoLocalAskActivity(operation) || !ReferenceEquals(verdict.RunIdentity, operation.RunIdentity)
            || verdict.IsIntegration != operation.IsIntegration || operation.FirstFailure is not null
            || operation.Failures.Count != 0 || operation.InputReaderEntered || operation.InputReadReturned
            || operation.InputReadBorrow is not null || operation.InputReadFailure is not null
            || operation.InputRefusalKey is not null || operation.LocalFailure is not null
            || operation.LocalFailureStage is not null || operation.InputReadKnownFailedReturned) return false;
        if (verdict.Stage == AssistantLocalRefusalStage.EquipmentPolicy)
            return operation.IsIntegration && SameOriginalEditor(operation)
                && ReferenceEquals(verdict, operation.LocalRefusalBodyReturn)
                && verdict.RefusalKey == "ui.adult.operator.permission.is.required.for.equipment.enrollment";
        if (operation.LocalRefusalBodyReturn is not null || operation.OriginalBodyTask is not null) return false;
        if (verdict.Stage == AssistantLocalRefusalStage.BusyBeforePublication)
            return operation.Publication is null && verdict.RefusalKey is null;
        if (operation.Publication is not { } publication || !IsCurrentPublication(publication)) return false;
        return verdict.Stage switch
        {
            AssistantLocalRefusalStage.Context => verdict.RefusalKey == "ui.profile.context.changed.refresh.to.load.this.profile.s.content",
            AssistantLocalRefusalStage.Client => verdict.RefusalKey == "ui.configure.a.gateway.in.profile.local.projects.remain.available",
            AssistantLocalRefusalStage.Authentication => verdict.RefusalKey == "ui.sign.in.and.select.a.profile.for.this.action",
            AssistantLocalRefusalStage.BusyAdmission => verdict.RefusalKey is null,
            _ => false
        };
    }
    private bool LocalFailureEligible(AssistantSubmission operation, AssistantLocalFailureReceipt receipt)
    {
        if (!NoLocalAskActivity(operation) || !operation.IsIntegration || !SameOriginalEditor(operation)
            || !ReferenceEquals(receipt.RunIdentity, operation.RunIdentity)
            || operation.LocalFailureStage != receipt.Stage || !ReferenceEquals(operation.LocalFailure, receipt.Failure)
            || !ReferenceEquals(operation.FirstFailure, receipt.Failure) || !ReferenceEquals(operation.FirstFailureReceiver, this)
            || operation.Failures.Count != 1 || !ReferenceEquals(operation.Failures[0], receipt.Failure)
            || !operation.InputReaderEntered || operation.LocalRefusalBodyReturn is not null) return false;
        return receipt.Stage switch
        {
            AssistantLocalFailureStage.UnsupportedIntegrationKind => operation.InputReadReturned
                && operation.InputReadBorrow is null && operation.InputReadFailure is null
                && operation.InputRefusalKey == "ui.select.a.supported.integration.kind"
                && !operation.LocalNullSplitCallEnded && !operation.InputReadKnownFailedReturned,
            AssistantLocalFailureStage.NullIntegrationEntitiesSplit => !operation.InputReadReturned
                && operation.LocalNullSplitCallEnded && ReferenceEquals(operation.InputReadFailure, receipt.Failure)
                && operation.InputRefusalKey is null
                && (operation.InputReadBorrow is not null || operation.InputReadKnownFailedReturned
                    && ReferenceEquals(operation.LocalReaderFailureAcknowledgement, receipt.Failure)
                    && operation.LocalReaderOrderedAcknowledgements is { Length: 1 } acknowledged
                    && ReferenceEquals(acknowledged[0].OriginalReceiver, operation)
                    && ReferenceEquals(acknowledged[0].Error, receipt.Failure)),
            _ => false
        };
    }
    private bool AcknowledgeKnownNullSplitReader(AssistantSubmission operation, AssistantLocalFailureReceipt receipt)
    {
        if (operation.InputReadKnownFailedReturned) return LocalFailureEligible(operation, receipt);
        if (operation.InputReadBorrow is not { } borrow || !LocalFailureEligible(operation, receipt)
            || !ReferenceEquals(borrow.FirstFailure, receipt.Failure)) return false;
        var observed = borrow.Failures;
        if (observed.Count != 1 || !ReferenceEquals(observed[0].OriginalReceiver, operation)
            || !ReferenceEquals(observed[0].Error, receipt.Failure)) return false;
        // The actual supported-kind/null Split has unwound with its exact failure. No source raw
        // alias escaped the synchronous copier; all original body/request/full Tasks are now joined.
        var acknowledged = new[] { new FormRecoveryFailure(operation, receipt.Failure) };
        operation.LocalReaderFailureAcknowledgement = receipt.Failure; // Explicit original final-use/error adoption.
        operation.LocalReaderOrderedAcknowledgements = acknowledged;
        if (!FormRecovery.TryReturnSnapshotBorrow(borrow, this, operation, receipt.Failure, acknowledged)) return false;
        operation.InputReadKnownFailedReturned = true;
        operation.InputReadBorrow = null; // Only a positive failed-reader return clears custody; never a clean read flag.
        return true;
    }
    private bool TryRetireAdditionalLocalOutcome(AssistantSubmission operation)
    {
        if (operation.Frame is not { } frame || operation.RequiredReturns is not { } facts
            || operation.LocalRequestReturn is not { } outcome
            || operation.ActualFullTask is not { IsCompletedSuccessfully: true } full
            || operation.OriginalProducerTask is not { IsCompletedSuccessfully: true } producer
            || operation.OriginalRequestTask is not Task<IAssistantLocalRequestOutcome?> { IsCompletedSuccessfully: true } request)
            return false;
        var refusal = outcome as AssistantLocalRefusalVerdict; var failure = outcome as AssistantLocalFailureReceipt;
        if (refusal is not null ? !LocalRefusalEligible(operation, refusal)
            : failure is null || !LocalFailureEligible(operation, failure)) return false;
        try
        {
            // This original owner runs outside the prior full callback graph and rejoins actual Tasks.
            full.GetAwaiter().GetResult(); producer.GetAwaiter().GetResult();
            if (!ReferenceEquals(request.GetAwaiter().GetResult(), outcome)) return false;
            if (refusal?.Stage == AssistantLocalRefusalStage.EquipmentPolicy)
            {
                if (operation.OriginalBodyTask is not Task<AssistantLocalRefusalVerdict?> { IsCompletedSuccessfully: true } body
                    || !ReferenceEquals(body.GetAwaiter().GetResult(), refusal)) return false;
            }
            else if (failure is not null)
            {
                if (operation.OriginalBodyTask is not { IsFaulted: true } body) return false;
                Exception? observedFailure = null;
                try { body.GetAwaiter().GetResult(); }
                catch (Exception error) { observedFailure = error; }
                if (!ReferenceEquals(observedFailure, failure.Failure)) return false;
                var errors = frame.Failures;
                if (!ReferenceEquals(frame.FirstFailure, failure.Failure) || !ReferenceEquals(frame.FirstFailureReceiver, this)
                    || errors.Count != 1 || !ReferenceEquals(errors[0].OriginalReceiver, this)
                    || !ReferenceEquals(errors[0].Error, failure.Failure)) return false;
            }
            if (!FormRecovery.ObserveRequiredReturn(facts, 0, null) || !FormRecovery.ObserveRequiredReturn(facts, 1, outcome)
                || !FormRecovery.ObserveFullReturn(facts, full)
                || !FormRecovery.TrySealOptionalAdmissionAfterFullReturn(facts, this, out var closure)) return false;
            operation.LocalOptionalClosure = closure;
            var optionalCount = operation.IsIntegration ? 1 : 3;
            for (var index = 0; index < optionalCount; index++)
            {
                if (!FormRecovery.TryGetProvedOptionalNonEntry(facts, closure, index + 2, out var witness)) return false;
                operation.LocalNonEntryWitnesses[index] = witness;
            }
            if (failure?.Stage == AssistantLocalFailureStage.NullIntegrationEntitiesSplit
                && !AcknowledgeKnownNullSplitReader(operation, failure)) return false;
            FormRecoverySession<ConnectedAssistantRawForm>.RetirementPreparation? preparation;
            if (refusal is not null)
            {
                if (!LocalRefusalEligible(operation, refusal) || operation.LocalRefusalAcknowledgement is { } prior
                    && !ReferenceEquals(prior, refusal)) return false;
                FormRecovery.ObserveActionReturn(frame, refusal); // Genuine local typed return, separate from any send DTO.
                operation.LocalRefusalAcknowledgement = refusal;
                if (!FormRecovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownReturn,
                    refusal, operation.LocalRefusalAcknowledgement, null, Array.Empty<FormRecoveryFailure>(), out preparation)
                    || !LocalRefusalEligible(operation, refusal)) return false;
            }
            else
            {
                if (!LocalFailureEligible(operation, failure!) || operation.LocalFailureAcknowledgement is { } prior
                    && !ReferenceEquals(prior, failure)) return false;
                // Exactly the source-marked local fault is adopted; no action return or null/full fault is invented.
                var acknowledged = new[] { new FormRecoveryFailure(this, failure!.Failure) };
                operation.LocalFailureAcknowledgement = failure;
                if (!FormRecovery.TryPrepareResolvedRetirement(facts, this, FormRecoveryResolution.KnownFailure,
                    failure, operation.LocalFailureAcknowledgement, failure.Failure, acknowledged, out preparation)
                    || !LocalFailureEligible(operation, failure)) return false;
            }
            return CommitPreparedAssistantRetirement(operation, frame, preparation!);
        }
        catch (Exception bookkeeping) { RecordBookkeepingFailure(operation, bookkeeping); return false; }
    }

    private bool CommitPreparedAssistantRetirement(AssistantSubmission operation,
        FormRecoverySession<ConnectedAssistantRawForm>.OriginalAction frame,
        FormRecoverySession<ConnectedAssistantRawForm>.RetirementPreparation preparation)
    {
        var oldLast = LastAssistantSubmission; var oldRun = LastRunSubmission;
        var links = new List<AssistantSubmission>(); var released = false;
        void RestoreUncutLinks()
        {
            if (!released || frame.IsExplicitlyRetired) return;
            if (ReferenceEquals(oldLast, operation) && LastAssistantSubmission is null) LastAssistantSubmission = oldLast;
            if (ReferenceEquals(oldRun, operation) && LastRunSubmission is null) LastRunSubmission = oldRun;
            foreach (var link in links) link.Previous = operation;
            released = false;
        }
        try
        {
            operation.RetirementPreparation = preparation;
            // The UI/read/approval fences hold only the same opaque identity, not this graph.
            // Actual pending work still holds this receiver and cannot reach the terminal guard above.
            foreach (var link in _assistantCustody)
                if (ReferenceEquals(link.Previous, operation)) links.Add(link);
            released = true;
            foreach (var link in links) link.Previous = operation.Previous;
            if (ReferenceEquals(LastAssistantSubmission, operation)) LastAssistantSubmission = null;
            if (ReferenceEquals(LastRunSubmission, operation)) LastRunSubmission = null;
            if (!FormRecovery.ConfirmOriginalBorrowRelease(preparation!, this) ||
                !FormRecovery.TryCommitRetirement(preparation!, out var receipt))
            { RestoreUncutLinks(); return false; }
            operation.RetirementReceipt = receipt; // Rootless identity/ordinal only, no history graph.
            return true;
        }
        catch (Exception bookkeeping)
        { RestoreUncutLinks(); RecordBookkeepingFailure(operation, bookkeeping); return false; }
    }

    internal bool TryAcknowledgeAssistantInputReadFailure(AssistantSubmission operation,
        Exception exactFirstFailure, FormRecoveryFailure[] exactOrderedFailures)
    {
        if (operation is null) return false;
        return OrderedFailureReaderCustody.TryAcknowledgeFailedBorrow(
            _formRecovery, this, operation, operation.InputReadBorrow,
            operation.InputReadReturned, operation.InputReadKnownFailedReturned,
            operation.InputReadFailure, exactFirstFailure, exactOrderedFailures,
            () =>
            {
                operation.LocalReaderFailureAcknowledgement = exactFirstFailure;
                operation.LocalReaderOrderedAcknowledgements = (FormRecoveryFailure[])exactOrderedFailures.Clone();
                operation.InputReadKnownFailedReturned = true;
                operation.InputReadBorrow = null;
            });
    }

    internal bool TryRelinquishClosedAssistantInput(out FormRecoveryClosedSnapshotReceipt? receipt)
    {
        receipt = null;
        return _formRecovery is { } recovery
            && recovery.TryGetOwnedInputStamp(out var exactCurrent)
            && recovery.TryRelinquishClosedInput(this, exactCurrent, out receipt);
    }
}
