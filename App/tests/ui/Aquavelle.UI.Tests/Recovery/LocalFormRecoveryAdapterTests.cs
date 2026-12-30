// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Reflection;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Recovery;
using Aquavelle.UI.Shell;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Avalonia.Presentation;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Features.Connected;

// Reuse the existing real App/root composition helpers in this partial fixture.
// These managed source cases grant no persistent checkpoint, native exit or recovery authority.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData("name")]
    [InlineData("currency")]
    public async Task LocalProfileOriginalSaveKeepsExactTasksAndLaterRawEdits(string field)
    {
        var service = new FormProfiles { Hold = true };
        using var profile = await FormProfileAsync(service);
        profile.DisplayName = "  Submitted name  "; profile.PreferredCurrency = Currency.EUR;
        var full = profile.SaveCommand.ExecuteAsync(null);
        try
        {
            await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var operation = Assert.IsType<LocalProfileViewModel.ProfileSaveOperation>(profile.LastSaveOperation);
            Assert.Same(operation, operation.Frame.OriginalReceiver); Assert.Same(service, operation.OriginalService);
            Assert.Equal(("  Submitted name  ", Currency.EUR), service.Arguments);
            Assert.True(operation.InputReadReturned); Assert.Null(operation.InputReadBorrow); Assert.Null(operation.InputReadFailure);
            Assert.Equal("  Submitted name  ", operation.SubmittedValues!.DisplayName);
            AssertProfileCapturedRaw(profile, operation, raw => Assert.Equal("  Submitted name  ", raw.DisplayName));
            Assert.Same(full, operation.Frame.ActualFullTask); Assert.False(full.IsCompleted);
            if (field == "name") profile.DisplayName = "Later unfinished name"; else profile.PreferredCurrency = Currency.USD;
            var current = ProfileInputStamp(profile);
            var name = profile.DisplayName; var currency = profile.PreferredCurrency;
            service.Complete(); await full;
            Assert.Same(service.Returned.Task, operation.OriginalServiceTask);
            Assert.NotSame(operation.OriginalServiceTask, operation.ActualServiceTask);
            Assert.Equal(name, profile.DisplayName); Assert.Equal(currency, profile.PreferredCurrency);
            Assert.Equal("Submitted name", profile.SavedDisplayName); Assert.True(profile.IsDirty);
            Assert.Equal(current.InputVersion, ProfileInputStamp(profile).InputVersion);
            Assert.Same(service.LastReturned, operation.Frame.ActualReturnedValue); Assert.True(operation.Frame.OriginalReturnObserved);
            Assert.Null(operation.Frame.FirstFailure); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
            Assert.Equal(1, service.Saves); Assert.Contains("saved", profile.SaveMessage, StringComparison.OrdinalIgnoreCase);
            profile.DiscardCommand.Execute(null);
            Assert.Equal("Submitted name", profile.DisplayName); Assert.Equal(Currency.EUR, profile.PreferredCurrency);
            Assert.False(profile.IsDirty); Assert.Equal(1, service.Saves);
            profile.DisplayName = "Explicit next name"; profile.PreferredCurrency = Currency.USD;
            await profile.SaveCommand.ExecuteAsync(null);
            Assert.Equal(("Explicit next name", Currency.USD), service.Arguments); Assert.Equal(2, service.Saves);
            profile.DisplayName = "Unsaved after next save"; profile.DiscardCommand.Execute(null);
            Assert.Equal("Explicit next name", profile.DisplayName); Assert.False(profile.IsDirty);
            using var reopened = await FormProfileAsync(service);
            Assert.Equal(profile.DisplayName, reopened.DisplayName); Assert.Equal(profile.SavedDisplayName, reopened.SavedDisplayName);
            Assert.Equal(profile.PreferredCurrency, reopened.PreferredCurrency); Assert.False(reopened.IsDirty);
        }
        finally { service.Complete(); await full; }
    }

    [AvaloniaTheory]
    [InlineData("validation")]
    [InlineData("failure")]
    [InlineData("cancelled")]
    public async Task LocalProfileCaughtFailureRetainsOriginalChildAndUnchangedInput(string outcome)
    {
        var service = new FormProfiles { Hold = true }; using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Keep failed raw name";
        var full = profile.SaveCommand.ExecuteAsync(null);
        try
        {
            await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var operation = Assert.IsType<LocalProfileViewModel.ProfileSaveOperation>(profile.LastSaveOperation);
            var raw = ProfileInputStamp(profile);
            Exception error = outcome switch
            {
                "validation" => new ArgumentException("Synthetic invalid name", "displayName"),
                "cancelled" => new OperationCanceledException("Original save cancellation"),
                _ => new InvalidOperationException("Original save failure")
            };
            if (outcome == "cancelled") profile.SaveCommand.Cancel();
            service.Returned.TrySetException(error); await full;
            Assert.Same(error, operation.Frame.FirstFailure); Assert.Same(service.Returned.Task, operation.Frame.FirstFailureReceiver);
            Assert.Single(operation.Frame.Failures); Assert.False(operation.Frame.OriginalReturnObserved);
            Assert.Equal("Keep failed raw name", profile.DisplayName); Assert.True(profile.IsDirty);
            Assert.Equal(raw.InputVersion, ProfileInputStamp(profile).InputVersion);
            Assert.True(operation.Frame.ActualFullTask!.IsCompletedSuccessfully); // Existing presentation catch is not domain success.
            Assert.Equal(1, service.Saves); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
        }
        finally { service.Complete(); await full; }
    }

    [AvaloniaTheory]
    [InlineData("IsSaving", false)]
    [InlineData("IsSaving", true)]
    [InlineData("ValidationTarget", false)]
    [InlineData("ValidationTarget", true)]
    [InlineData("SaveMessage", false)]
    [InlineData("SaveMessage", true)]
    public async Task LocalProfileOpeningPublicationRetainsOriginalFirstAndFaultedProducer(string property, bool changedPhase)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Original unfinished raw profile"; profile.PreferredCurrency = Currency.EUR;
        profile.ValidationTarget = "Earlier validation target";
        var baseline = profile.SavedDisplayName; var raw = (profile.DisplayName, profile.PreferredCurrency);
        var input = ProfileInputStamp(profile);
        var failure = new InvalidOperationException("Original profile opening listener failure");
        var threw = false;
        void FailOriginalPublication(string? name)
        {
            if (name != property || threw) return;
            threw = true; throw failure;
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!changedPhase) FailOriginalPublication(args.PropertyName); };
        PropertyChangedEventHandler changed = (_, args) => { if (changedPhase) FailOriginalPublication(args.PropertyName); };
        profile.PropertyChanging += changing; profile.PropertyChanged += changed;
        Task full;
        try
        {
            full = profile.SaveCommand.ExecuteAsync(null);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => full));
        }
        finally { profile.PropertyChanging -= changing; profile.PropertyChanged -= changed; }
        var operation = Assert.IsType<LocalProfileViewModel.ProfileSaveOperation>(profile.LastSaveOperation);
        Assert.True(threw); Assert.Equal(0, service.Saves);
        Assert.Same(profile, operation.FirstFailureReceiver); Assert.Same(failure, operation.FirstFailure);
        Assert.Same(profile, operation.Frame.FirstFailureReceiver); Assert.Same(failure, operation.Frame.FirstFailure);
        Assert.Single(operation.Frame.Failures); Assert.Same(operation, operation.Frame.OriginalReceiver);
        Assert.Same(full, operation.ActualFullTask); Assert.Same(full, operation.Frame.ActualFullTask); Assert.True(full.IsFaulted);
        Assert.Null(operation.OriginalServiceTask); Assert.Null(operation.ActualServiceTask); Assert.False(operation.ReturnObserved);
        Assert.Null(operation.BookkeepingFailure); Assert.Null(profile.FormBookkeepingFailure);
        Assert.Equal(baseline, profile.SavedDisplayName); Assert.Equal("Original unfinished raw profile", profile.DisplayName);
        Assert.Equal(Currency.EUR, profile.PreferredCurrency); Assert.True(profile.IsDirty);
        Assert.Equal(raw.DisplayName, operation.SubmittedValues!.DisplayName);
        Assert.Equal(raw.PreferredCurrency, operation.SubmittedValues.PreferredCurrency);
        Assert.Equal(operation.ExpectedInputStamp.InputVersion, ProfileInputStamp(profile).InputVersion);
        Assert.True(ProfileInputStamp(profile).InputVersion > input.InputVersion);
        Assert.False(profile.IsSaving); Assert.Null(operation.OpeningCleanupFailure);
        // This is a new explicit user action after the original fault, never an automatic replay.
        await profile.SaveCommand.ExecuteAsync(null);
        Assert.Equal(1, service.Saves); Assert.False(profile.IsDirty); Assert.Same(failure, operation.FirstFailure);
        var cleanup = new PresentationCleanup(); var drain = profile.BeginStop(cleanup); cleanup.ThrowIfFailed();
        await drain.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Same(drain, profile.BeginStop(cleanup)); Assert.Equal(1, service.Saves);
        Assert.Same(failure, operation.FirstFailure); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
    }

    [AvaloniaTheory]
    [InlineData("SavedDisplayName", "failure")]
    [InlineData("SavedDisplayName", "argument")]
    [InlineData("SavedDisplayName", "cancelled")]
    [InlineData("DisplayName", "failure")]
    [InlineData("DisplayName", "argument")]
    [InlineData("DisplayName", "cancelled")]
    public async Task LocalProfileReturnedPublicationFailureKeepsSavedStatusOriginalFirstAndLaterRaw(string property, string failureKind)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "  Committed original name  "; profile.PreferredCurrency = Currency.EUR;
        Exception error = failureKind switch
        {
            "argument" => new ArgumentException("Original returned-publication validation-shaped error", "displayName"),
            "cancelled" => new OperationCanceledException("Original returned-publication cancellation-shaped error"),
            _ => new InvalidOperationException("Original returned-publication failure")
        };
        var published = false; FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp? laterRaw = null;
        void FailOriginalPublication(string? name, bool changingPhase)
        {
            if (published || name != property || profile.LastSaveOperation?.ReturnObserved != true) return;
            if (changingPhase != (property == nameof(profile.DisplayName))) return;
            published = true;
            profile.DisplayName = "Later raw after committed return"; profile.PreferredCurrency = Currency.USD;
            laterRaw = ProfileInputStamp(profile);
            if (failureKind == "cancelled") profile.SaveCommand.Cancel();
            throw error;
        }
        PropertyChangingEventHandler changing = (_, args) => FailOriginalPublication(args.PropertyName, true);
        PropertyChangedEventHandler changed = (_, args) => FailOriginalPublication(args.PropertyName, false);
        profile.PropertyChanging += changing; profile.PropertyChanged += changed;
        Task full;
        try { full = profile.SaveCommand.ExecuteAsync(null); await full; }
        finally { profile.PropertyChanging -= changing; profile.PropertyChanged -= changed; }
        var operation = profile.LastSaveOperation!;
        Assert.True(published); Assert.Equal(1, service.Saves); Assert.True(operation.ReturnObserved);
        Assert.Same(service.LastReturned, operation.ActualReturnedValue);
        Assert.Same(service.LastReturned, operation.Frame.ActualReturnedValue); Assert.True(operation.Frame.OriginalReturnObserved);
        Assert.Same(profile, operation.FirstFailureReceiver); Assert.Same(error, operation.FirstFailure);
        Assert.Same(profile, operation.Frame.FirstFailureReceiver); Assert.Same(error, operation.Frame.FirstFailure);
        Assert.Single(operation.Frame.Failures); Assert.Same(full, operation.ActualFullTask);
        Assert.Same(full, operation.Frame.ActualFullTask); Assert.True(full.IsCompletedSuccessfully); // Original catch is not error-free UI publication.
        Assert.Equal("  Committed original name  ", operation.SubmittedValues!.DisplayName);
        Assert.Equal("Committed original name", profile.SavedDisplayName);
        Assert.Equal("Later raw after committed return", profile.DisplayName); Assert.Equal(Currency.USD, profile.PreferredCurrency);
        Assert.Equal(laterRaw!.InputVersion, ProfileInputStamp(profile).InputVersion); Assert.True(profile.IsDirty);
        Assert.False(profile.IsSaving); Assert.Null(operation.OpeningCleanupFailure);
        Assert.Null(operation.BookkeepingFailure); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
        Assert.Contains("saved", profile.SaveMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("discard", profile.SaveMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("previous", profile.SaveMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cancelled", profile.SaveMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(string.Empty, profile.ValidationTarget); // A borrowed post-return ArgumentException is not input refusal.
        profile.DiscardCommand.Execute(null);
        Assert.Equal("Committed original name", profile.DisplayName); Assert.Equal(Currency.EUR, profile.PreferredCurrency);
        Assert.False(profile.IsDirty); Assert.Equal(1, service.Saves); Assert.Same(error, operation.FirstFailure);
    }

    [AvaloniaFact]
    public async Task LocalProfileCapturesSubmittedArgumentsBeforeOriginalBusyPublication()
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Original submitted name"; profile.PreferredCurrency = Currency.EUR;
        var changed = false;
        PropertyChangedEventHandler observer = (_, change) =>
        {
            if (change.PropertyName != nameof(profile.IsSaving) || !profile.IsSaving || changed) return;
            changed = true; profile.DisplayName = "New input before background entry"; profile.PreferredCurrency = Currency.USD;
        };
        profile.PropertyChanged += observer;
        try { await profile.SaveCommand.ExecuteAsync(null); }
        finally { profile.PropertyChanged -= observer; }
        Assert.True(changed); Assert.Equal(("Original submitted name", Currency.EUR), service.Arguments);
        Assert.Equal("Original submitted name", profile.LastSaveOperation!.SubmittedValues!.DisplayName);
        Assert.Equal("New input before background entry", profile.DisplayName); Assert.Equal(Currency.USD, profile.PreferredCurrency);
        Assert.True(profile.IsDirty); Assert.True(profile.LastSaveOperation.Frame.OriginalReturnObserved); Assert.Equal(1, service.Saves);
    }

    [AvaloniaTheory]
    [InlineData("DisplayName")]
    [InlineData("PreferredCurrency")]
    public async Task LocalProfileSavePublicationCannotOverwriteReentrantNewInput(string property)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "  Normalize original  "; profile.PreferredCurrency = Currency.EUR;
        var changed = false;
        PropertyChangingEventHandler observer = (_, change) =>
        {
            if (change.PropertyName != property || changed) return;
            changed = true; profile.DisplayName = "Observer's newer raw name";
        };
        profile.PropertyChanging += observer;
        try { await profile.SaveCommand.ExecuteAsync(null); }
        finally { profile.PropertyChanging -= observer; }
        Assert.True(changed); Assert.Equal("Observer's newer raw name", profile.DisplayName);
        Assert.True(profile.IsDirty);
        AssertProfileSnapshot(profile, snapshot => Assert.Equal("Observer's newer raw name", snapshot.ImmutablePayload.ImmutableRawInput.DisplayName));
        Assert.True(profile.LastSaveOperation!.Frame.OriginalReturnObserved); Assert.Equal(1, service.Saves);
    }

    [AvaloniaFact]
    public async Task LocalProfileCaptureRefusalKeepsLiveDirtyInputAndDoesNotEnterSave()
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        var previous = ProfileInputStamp(profile); var raw = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1);
        profile.DisplayName = raw; await profile.SaveCommand.ExecuteAsync(null);
        Assert.Same(raw, profile.DisplayName); Assert.True(profile.IsDirty); Assert.Equal(0, service.Saves);
        Assert.Null(profile.LastSaveOperation); Assert.NotNull(profile.FormCaptureFailure); Assert.NotNull(profile.FirstFormCaptureFailure);
        Assert.Same(previous, ProfileInputStamp(profile));
        profile.DisplayName = "Explicit repaired input"; await profile.SaveCommand.ExecuteAsync(null);
        Assert.Equal(1, service.Saves); Assert.Null(profile.FormCaptureFailure); Assert.NotNull(profile.FirstFormCaptureFailure);
        Assert.False(profile.IsDirty); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalProfileRefusedAdmissionNeverBecomesAnOriginalAction(bool close)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Unsubmitted raw input"; var snapshot = ProfileInputStamp(profile);
        var admission = (OperationAdmission)typeof(LocalProfileViewModel).GetField("_operations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(profile)!;
        var held = new List<OperationAdmission.Reservation>();
        try
        {
            if (close) profile.SealInteractiveAdmission();
            else for (var i = 0; i < 4; i++) { Assert.True(admission.TryReserve(out var slot)); held.Add(slot!); }
            await profile.SaveCommand.ExecuteAsync(null);
            Assert.Equal(0, service.Saves); Assert.Null(profile.LastSaveOperation);
            Assert.Same(snapshot, ProfileInputStamp(profile)); Assert.Equal("Unsubmitted raw input", profile.DisplayName);
        }
        finally { foreach (var slot in held) slot.AbandonBeforeTask(); }
    }

    [AvaloniaFact]
    public async Task LocalProfileClosedIntakeStillRetainsAndJoinsItsOriginalInFlightSave()
    {
        var service = new FormProfiles { Hold = true }; using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Submitted before closure"; var full = profile.SaveCommand.ExecuteAsync(null);
        try
        {
            await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var operation = profile.LastSaveOperation!; var cleanup = new PresentationCleanup();
            var drain = profile.BeginStop(cleanup); cleanup.ThrowIfFailed();
            Assert.False(drain.IsCompleted); Assert.Same(full, operation.Frame.ActualFullTask);
            Assert.Throws<InvalidOperationException>(() => profile.FormRecovery.AcceptOwnedInput(new LocalProfileRawForm("Forbidden", Currency.INR)));
            service.Complete(); await full; await drain.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Same(service.LastReturned, operation.Frame.ActualReturnedValue);
            Assert.Equal("Submitted before closure", profile.DisplayName); Assert.Equal("Original local name", profile.SavedDisplayName);
            Assert.Equal(1, service.Saves); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
        }
        finally { service.Complete(); await full; }
    }

    [AvaloniaTheory]
    [InlineData("title")]
    [InlineData("description")]
    [InlineData("context")]
    public async Task LocalProjectSaveFreezesOriginalArgumentsAndPreservesNewerEditor(string field)
    {
        var service = new FormLocal { HoldProject = true }; using var local = await FormWorkspaceAsync(service, false);
        local.ProjectTitle = "  Submitted project  "; local.ProjectDescription = " Submitted details ";
        var full = local.SaveProjectCommand.ExecuteAsync(null);
        try
        {
            await service.ProjectStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var operation = local.LastSaveOperation!;
            Assert.Equal(((Guid?)service.Project.Id, "  Submitted project  ", " Submitted details "), service.ProjectArguments);
            Assert.Same(full, operation.Frame.ActualFullTask);
            Assert.Equal(service.Project.Id, operation.SubmittedValues!.EditingProjectId);
            if (field == "title") local.ProjectTitle = "New project title";
            else if (field == "description") local.ProjectDescription = "New project details";
            else local.CurrentProject = new(Guid.NewGuid(), "Different selected project", "Different details", DateTime.UtcNow, DateTime.UtcNow);
            var expected = ReadWorkspaceRaw(local); var expectedStamp = WorkspaceInputStamp(local);
            service.CompleteProject(); await full;
            Assert.Same(service.ProjectReturned.Task, operation.OriginalServiceTask);
            Assert.Equal(expectedStamp.InputVersion, WorkspaceInputStamp(local).InputVersion); Assert.Equal(expected, ReadWorkspaceRaw(local));
            Assert.Equal(expected.ProjectTitle, local.ProjectTitle); Assert.Equal(expected.ProjectDescription, local.ProjectDescription);
            Assert.Equal(expected.CurrentProjectId, local.CurrentProject?.Id);
            Assert.Equal(expected.EditingProjectId, ReadWorkspaceRaw(local).EditingProjectId);
            Assert.Same(service.LastProjectReturn, operation.Frame.ActualReturnedValue); Assert.Equal(1, service.ProjectSaves);
            Assert.False(local.FormRecovery.HasCurrentCheckpoint);
            local.DiscardProjectCommand.Execute(null);
            Assert.Equal(field == "context" ? "Original project" : "Submitted project", local.ProjectTitle);
            Assert.Equal(field == "context" ? "Original details" : "Submitted details", local.ProjectDescription);
            Assert.False(local.HasProjectDraft); Assert.Equal(1, service.ProjectSaves);
        }
        finally { service.CompleteProject(); await full; }
    }

    [AvaloniaTheory]
    [InlineData("title")]
    [InlineData("body")]
    [InlineData("kind")]
    [InlineData("completion")]
    public async Task LocalEntrySaveKeepsSubmittedIdsAndAllLaterRawFields(string field)
    {
        var service = new FormLocal { HoldEntry = true }; using var local = await FormWorkspaceAsync(service, true);
        local.EntryTitle = "  Submitted task  "; local.EntryBody = " Original body ";
        var full = local.SaveEntryCommand.ExecuteAsync(null);
        try
        {
            await service.EntryStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var operation = local.LastSaveOperation!;
            Assert.Equal(((Guid?)service.Entry.Id, service.Project.Id, WorkspaceEntryKind.Task, "  Submitted task  ", " Original body ", false), service.EntryArguments);
            Assert.Same(full, operation.Frame.ActualFullTask);
            if (field == "title") local.EntryTitle = "Later title";
            else if (field == "body") local.EntryBody = "Later body";
            else if (field == "kind") local.EntryKind = WorkspaceEntryKind.Plan;
            else local.IsCompleted = true;
            var raw = ReadWorkspaceRaw(local); var rawStamp = WorkspaceInputStamp(local);
            service.CompleteEntry(); await full;
            Assert.Same(service.EntryReturned.Task, operation.OriginalServiceTask);
            Assert.Equal(rawStamp.InputVersion, WorkspaceInputStamp(local).InputVersion); Assert.Equal(raw, ReadWorkspaceRaw(local));
            Assert.Equal((raw.EntryTitle, raw.EntryBody, raw.EntryKind, raw.IsCompleted), (local.EntryTitle, local.EntryBody, local.EntryKind, local.IsCompleted));
            Assert.Equal(service.Entry.Id, raw.EditingEntryId); Assert.Equal(service.Project.Id, raw.CurrentProjectId);
            Assert.True(local.HasEntryDraft); Assert.Same(service.LastEntryReturn, operation.Frame.ActualReturnedValue);
            Assert.Equal(1, service.EntrySaves); Assert.False(local.FormRecovery.HasCurrentCheckpoint);
            local.DiscardEntryCommand.Execute(null);
            Assert.Equal(("Submitted task", "Original body", WorkspaceEntryKind.Task, false),
                (local.EntryTitle, local.EntryBody, local.EntryKind, local.IsCompleted));
            Assert.False(local.HasEntryDraft); Assert.Equal(1, service.EntrySaves);
        }
        finally { service.CompleteEntry(); await full; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalWorkspaceCaughtSaveFailureKeepsOriginalErrorAndRawInput(bool entry)
    {
        var service = new FormLocal { HoldProject = !entry, HoldEntry = entry }; using var local = await FormWorkspaceAsync(service, entry);
        if (entry) local.EntryTitle = "Failed entry raw"; else local.ProjectTitle = "Failed project raw";
        var full = entry ? local.SaveEntryCommand.ExecuteAsync(null) : local.SaveProjectCommand.ExecuteAsync(null);
        try
        {
            await (entry ? service.EntryStarted.Task : service.ProjectStarted.Task).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var operation = local.LastSaveOperation!; var raw = operation.SubmittedValues!; var rawStamp = WorkspaceInputStamp(local);
            var failure = new ArgumentException("Original local save refusal");
            if (entry) service.EntryReturned.TrySetException(failure); else service.ProjectReturned.TrySetException(failure);
            await full;
            Assert.Same(failure, operation.Frame.FirstFailure); Assert.Same(operation.OriginalServiceTask, operation.Frame.FirstFailureReceiver);
            Assert.Single(operation.Frame.Failures); Assert.False(operation.Frame.OriginalReturnObserved);
            Assert.Equal(rawStamp.InputVersion, WorkspaceInputStamp(local).InputVersion); Assert.Equal(raw, ReadWorkspaceRaw(local));
            Assert.True(entry ? local.HasEntryDraft : local.HasProjectDraft); Assert.True(operation.Frame.ActualFullTask!.IsCompletedSuccessfully);
            Assert.Equal(1, service.ProjectSaves + service.EntrySaves);
        }
        finally { service.CompleteProject(); service.CompleteEntry(); await full; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalWorkspaceOpeningPublicationRetainsOriginalFirstAndFaultedProducer(bool changedPhase)
    {
        var service = new FormLocal(); using var local = await FormWorkspaceAsync(service, false);
        local.ProjectTitle = "Original unfinished project"; local.ProjectDescription = "Keep original details";
        var raw = ReadWorkspaceRaw(local); var rawStamp = WorkspaceInputStamp(local);
        var failure = new InvalidOperationException("Original workspace busy listener failure");
        var threw = false;
        void FailOriginalPublication(string? name)
        {
            if (name != nameof(local.IsBusy) || threw) return;
            threw = true; throw failure;
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!changedPhase) FailOriginalPublication(args.PropertyName); };
        PropertyChangedEventHandler changed = (_, args) => { if (changedPhase) FailOriginalPublication(args.PropertyName); };
        local.PropertyChanging += changing; local.PropertyChanged += changed;
        Task full;
        try
        {
            full = local.SaveProjectCommand.ExecuteAsync(null);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => full));
        }
        finally { local.PropertyChanging -= changing; local.PropertyChanged -= changed; }
        var operation = Assert.IsType<LocalWorkspaceViewModel.LocalSaveOperation>(local.LastSaveOperation);
        Assert.True(threw); Assert.Equal(0, service.ProjectSaves + service.EntrySaves);
        Assert.Same(local, operation.FirstFailureReceiver); Assert.Same(failure, operation.FirstFailure);
        Assert.Same(local, operation.Frame.FirstFailureReceiver); Assert.Same(failure, operation.Frame.FirstFailure);
        Assert.Single(operation.Frame.Failures); Assert.Same(operation, operation.Frame.OriginalReceiver);
        Assert.Same(full, operation.ActualFullTask); Assert.Same(full, operation.Frame.ActualFullTask); Assert.True(full.IsFaulted);
        Assert.Null(operation.OriginalServiceTask); Assert.Null(operation.ActualServiceTask); Assert.False(operation.ReturnObserved);
        Assert.Null(operation.BookkeepingFailure); Assert.Null(local.FormBookkeepingFailure);
        Assert.Equal(service.Project.Id, raw.EditingProjectId); Assert.Equal(service.Project.Id, local.CurrentProject!.Id);
        Assert.Equal("Original unfinished project", local.ProjectTitle); Assert.Equal("Keep original details", local.ProjectDescription);
        Assert.True(local.HasProjectDraft); Assert.Equal(raw.EditingProjectId, operation.SubmittedValues!.EditingProjectId);
        Assert.Equal(raw.ProjectTitle, operation.SubmittedValues!.ProjectTitle);
        Assert.Equal(raw.ProjectDescription, operation.SubmittedValues!.ProjectDescription);
        Assert.Equal(operation.SubmittedValues, ReadWorkspaceRaw(local));
        Assert.Equal(operation.ExpectedInputStamp.InputVersion, WorkspaceInputStamp(local).InputVersion);
        Assert.True(WorkspaceInputStamp(local).InputVersion > rawStamp.InputVersion);
        local.DiscardProjectCommand.Execute(null);
        Assert.Equal("Original project", local.ProjectTitle); Assert.Equal("Original details", local.ProjectDescription);
        Assert.False(local.HasProjectDraft); Assert.Equal(0, service.ProjectSaves);
        Assert.False(local.IsBusy); Assert.Null(operation.OpeningCleanupFailure);
        local.ProjectTitle = "Explicit next project save";
        await local.SaveProjectCommand.ExecuteAsync(null);
        Assert.Equal(1, service.ProjectSaves); Assert.False(local.HasProjectDraft); Assert.Same(failure, operation.FirstFailure);
        var cleanup = new PresentationCleanup(); var drain = local.BeginStop(cleanup); cleanup.ThrowIfFailed();
        await drain.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Same(drain, local.BeginStop(cleanup)); Assert.Same(failure, operation.FirstFailure);
        Assert.False(local.FormRecovery.HasCurrentCheckpoint);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LocalOpeningAndBusyResetFailuresKeepOriginalOrderAndUnknownCleanup(bool workspace, bool cleanupChangedPhase)
    {
        var first = new InvalidOperationException("Original opening publication FIRST");
        var cleanupError = new IOException("Original busy reset listener failure");
        if (!workspace)
        {
            var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
            profile.DisplayName = "Preserve raw after failed cleanup";
            var opened = false;
            PropertyChangedEventHandler changed = (_, args) =>
            {
                if (args.PropertyName != nameof(profile.IsSaving)) return;
                if (!opened && profile.IsSaving) { opened = true; throw first; }
                if (opened && !profile.IsSaving && cleanupChangedPhase) throw cleanupError;
            };
            PropertyChangingEventHandler changing = (_, args) =>
            { if (opened && profile.IsSaving && args.PropertyName == nameof(profile.IsSaving) && !cleanupChangedPhase) throw cleanupError; };
            profile.PropertyChanged += changed; profile.PropertyChanging += changing;
            Task full;
            AggregateException observed;
            try
            {
                full = profile.SaveCommand.ExecuteAsync(null);
                observed = await Assert.ThrowsAsync<AggregateException>(() => full);
            }
            finally { profile.PropertyChanged -= changed; profile.PropertyChanging -= changing; }
            var operation = profile.LastSaveOperation!;
            Assert.Equal(2, observed.InnerExceptions.Count); Assert.Same(first, observed.InnerExceptions[0]);
            Assert.Same(cleanupError, observed.InnerExceptions[1]); Assert.Same(cleanupError, operation.OpeningCleanupFailure);
            Assert.Same(first, operation.FirstFailure); Assert.Same(profile, operation.FirstFailureReceiver);
            Assert.Same(first, operation.Frame.FirstFailure); Assert.Same(profile, operation.Frame.FirstFailureReceiver);
            Assert.Collection(operation.Frame.Failures,
                fact => { Assert.Same(profile, fact.OriginalReceiver); Assert.Same(first, fact.Error); },
                fact => { Assert.Same(profile, fact.OriginalReceiver); Assert.Same(cleanupError, fact.Error); });
            Assert.Same(full, operation.ActualFullTask); Assert.Same(full, operation.Frame.ActualFullTask); Assert.True(full.IsFaulted);
            Assert.Null(operation.OriginalServiceTask); Assert.Null(operation.ActualServiceTask); Assert.False(operation.ReturnObserved);
            Assert.Equal(0, service.Saves); Assert.Equal("Preserve raw after failed cleanup", profile.DisplayName); Assert.True(profile.IsDirty);
            Assert.False(profile.IsSaving); // Own backing release survives a notification failure.
            var failures = new PresentationCleanup(); await profile.BeginStop(failures); failures.ThrowIfFailed();
            Assert.Same(cleanupError, operation.OpeningCleanupFailure); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
        }
        else
        {
            var service = new FormLocal(); using var local = await FormWorkspaceAsync(service, false);
            local.ProjectTitle = "Preserve project after failed cleanup";
            var opened = false;
            PropertyChangedEventHandler changed = (_, args) =>
            {
                if (args.PropertyName != nameof(local.IsBusy)) return;
                if (!opened && local.IsBusy) { opened = true; throw first; }
                if (opened && !local.IsBusy && cleanupChangedPhase) throw cleanupError;
            };
            PropertyChangingEventHandler changing = (_, args) =>
            { if (opened && local.IsBusy && args.PropertyName == nameof(local.IsBusy) && !cleanupChangedPhase) throw cleanupError; };
            local.PropertyChanged += changed; local.PropertyChanging += changing;
            Task full;
            AggregateException observed;
            try
            {
                full = local.SaveProjectCommand.ExecuteAsync(null);
                observed = await Assert.ThrowsAsync<AggregateException>(() => full);
            }
            finally { local.PropertyChanged -= changed; local.PropertyChanging -= changing; }
            var operation = local.LastSaveOperation!;
            Assert.Equal(2, observed.InnerExceptions.Count); Assert.Same(first, observed.InnerExceptions[0]);
            Assert.Same(cleanupError, observed.InnerExceptions[1]); Assert.Same(cleanupError, operation.OpeningCleanupFailure);
            Assert.Same(first, operation.FirstFailure); Assert.Same(local, operation.FirstFailureReceiver);
            Assert.Same(first, operation.Frame.FirstFailure); Assert.Same(local, operation.Frame.FirstFailureReceiver);
            Assert.Collection(operation.Frame.Failures,
                fact => { Assert.Same(local, fact.OriginalReceiver); Assert.Same(first, fact.Error); },
                fact => { Assert.Same(local, fact.OriginalReceiver); Assert.Same(cleanupError, fact.Error); });
            Assert.Same(full, operation.ActualFullTask); Assert.Same(full, operation.Frame.ActualFullTask); Assert.True(full.IsFaulted);
            Assert.Null(operation.OriginalServiceTask); Assert.Null(operation.ActualServiceTask); Assert.False(operation.ReturnObserved);
            Assert.Equal(0, service.ProjectSaves + service.EntrySaves); Assert.Equal("Preserve project after failed cleanup", local.ProjectTitle);
            Assert.True(local.HasProjectDraft); Assert.False(local.IsBusy); // Own backing release survives a notification failure.
            var failures = new PresentationCleanup(); await local.BeginStop(failures); failures.ThrowIfFailed();
            Assert.Same(cleanupError, operation.OpeningCleanupFailure); Assert.False(local.FormRecovery.HasCurrentCheckpoint);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalWorkspaceCopiesOriginalArgumentsBeforeBusyObserverAndBackgroundEntry(bool entry)
    {
        var service = new FormLocal(); using var local = await FormWorkspaceAsync(service, entry);
        if (entry) local.EntryTitle = "Original submitted task"; else local.ProjectTitle = "Original submitted project";
        var changed = false;
        PropertyChangedEventHandler observer = (_, change) =>
        {
            if (change.PropertyName != nameof(local.IsBusy) || !local.IsBusy || changed) return;
            changed = true;
            var admitted = local.LastSaveOperation!;
            Assert.True(admitted.InputReadReturned); Assert.Null(admitted.InputReadBorrow); Assert.Null(admitted.InputReadFailure);
            Assert.NotNull(admitted.SubmittedValues); Assert.Null(admitted.OriginalServiceTask);
            if (entry) { local.EntryTitle = "New task before background entry"; local.IsCompleted = true; }
            else local.ProjectTitle = "New project before background entry";
        };
        local.PropertyChanged += observer;
        try { await (entry ? local.SaveEntryCommand.ExecuteAsync(null) : local.SaveProjectCommand.ExecuteAsync(null)); }
        finally { local.PropertyChanged -= observer; }
        Assert.True(changed);
        if (entry)
        {
            Assert.Equal("Original submitted task", service.EntryArguments.Item4); Assert.False(service.EntryArguments.Item6);
            Assert.Equal("New task before background entry", local.EntryTitle); Assert.True(local.IsCompleted);
        }
        else { Assert.Equal("Original submitted project", service.ProjectArguments.Item2); Assert.Equal("New project before background entry", local.ProjectTitle); }
        Assert.True(entry ? local.HasEntryDraft : local.HasProjectDraft);
        Assert.True(local.LastSaveOperation!.Frame.OriginalReturnObserved); Assert.Equal(1, service.ProjectSaves + service.EntrySaves);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalWorkspaceCurrentSaveThenExplicitDiscardKeepsOriginalBehavior(bool entry)
    {
        var service = new FormLocal(); using var local = await FormWorkspaceAsync(service, entry);
        if (entry) { local.EntryTitle = "  Current task  "; local.EntryBody = "Current body"; await local.SaveEntryCommand.ExecuteAsync(null); }
        else { local.ProjectTitle = "  Current project  "; local.ProjectDescription = "Current details"; await local.SaveProjectCommand.ExecuteAsync(null); }
        var operation = local.LastSaveOperation!;
        Assert.True(operation.Frame.OriginalReturnObserved); Assert.Null(operation.Frame.FirstFailure);
        Assert.Same(entry ? service.LastEntryReturn : (object?)service.LastProjectReturn, operation.Frame.ActualReturnedValue);
        Assert.False(entry ? local.HasEntryDraft : local.HasProjectDraft);
        if (entry) { local.EntryTitle = "Later raw"; local.DiscardEntryCommand.Execute(null); Assert.Equal("Current task", local.EntryTitle); }
        else { local.ProjectTitle = "Later raw"; local.DiscardProjectCommand.Execute(null); Assert.Equal("Current project", local.ProjectTitle); }
        Assert.False(entry ? local.HasEntryDraft : local.HasProjectDraft); Assert.Equal(1, service.ProjectSaves + service.EntrySaves);
        Assert.False(local.FormRecovery.HasCurrentCheckpoint);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalWorkspaceReturnedSaveCannotOverwriteChangingObserverEdit(bool entry)
    {
        var service = new FormLocal(); using var local = await FormWorkspaceAsync(service, entry);
        if (entry) local.EntryTitle = "  Original task  "; else local.ProjectTitle = "  Original project  ";
        var property = entry ? nameof(local.EntryTitle) : nameof(local.ProjectTitle); var changed = false;
        PropertyChangingEventHandler observer = (_, change) =>
        {
            if (change.PropertyName != property || changed) return;
            changed = true; if (entry) local.EntryTitle = "Observer's later task"; else local.ProjectTitle = "Observer's later project";
        };
        local.PropertyChanging += observer;
        try { await (entry ? local.SaveEntryCommand.ExecuteAsync(null) : local.SaveProjectCommand.ExecuteAsync(null)); }
        finally { local.PropertyChanging -= observer; }
        Assert.True(changed); Assert.Equal(entry ? "Observer's later task" : "Observer's later project", entry ? local.EntryTitle : local.ProjectTitle);
        Assert.True(entry ? local.HasEntryDraft : local.HasProjectDraft); Assert.True(local.LastSaveOperation!.Frame.OriginalReturnObserved);
        Assert.Equal(1, service.ProjectSaves + service.EntrySaves);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalWorkspaceNewSaveRetainsNullEditingIdSeparateFromReturnedIdentity(bool entry)
    {
        var service = new FormLocal();
        using var local = entry ? await FormWorkspaceAsync(service, false) : new LocalWorkspaceViewModel(service, new NoFiles());
        if (entry)
        {
            local.EntryKind = WorkspaceEntryKind.Task; local.EntryTitle = "New task";
            await local.SaveEntryCommand.ExecuteAsync(null);
            Assert.Null(service.EntryArguments.Item1); Assert.Equal(service.Project.Id, service.EntryArguments.Item2);
            Assert.Null(local.LastSaveOperation!.SubmittedValues!.EditingEntryId);
            Assert.Equal(service.Entry.Id, ReadWorkspaceRaw(local).EditingEntryId);
            Assert.True(local.HasSavedEntry); Assert.False(local.CanChooseKind); Assert.False(local.HasEntryDraft);
        }
        else
        {
            local.ProjectTitle = "New project"; local.ProjectDescription = "New details";
            await local.SaveProjectCommand.ExecuteAsync(null);
            Assert.Null(service.ProjectArguments.Item1); Assert.Null(local.LastSaveOperation!.SubmittedValues!.EditingProjectId);
            Assert.Null(local.LastSaveOperation.SubmittedValues!.CurrentProjectId);
            Assert.Equal(service.Project.Id, local.CurrentProject!.Id);
            Assert.Equal(service.Project.Id, ReadWorkspaceRaw(local).EditingProjectId);
            Assert.False(local.HasProjectDraft);
        }
        Assert.True(local.LastSaveOperation!.Frame.OriginalReturnObserved); Assert.Equal(1, service.ProjectSaves + service.EntrySaves);
    }

    [AvaloniaTheory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task LocalWorkspaceLateCommitThenDiscardAndNextSaveUsesCommittedIdentity(bool entry, bool create, bool discardFirst)
    {
        var service = new FormLocal { HoldProject = !entry, HoldEntry = entry };
        using var local = create && !entry ? new LocalWorkspaceViewModel(service, new NoFiles())
            : await FormWorkspaceAsync(service, entry && !create);
        if (entry)
        { local.EntryKind = WorkspaceEntryKind.Task; local.EntryTitle = "  First committed task  "; local.EntryBody = "  First body  "; }
        else { local.ProjectTitle = "  First committed project  "; local.ProjectDescription = "  First details  "; }
        var first = entry ? local.SaveEntryCommand.ExecuteAsync(null) : local.SaveProjectCommand.ExecuteAsync(null);
        try
        {
            await (entry ? service.EntryStarted.Task : service.ProjectStarted.Task).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var original = local.LastSaveOperation!; var submitted = original.SubmittedValues!;
            Assert.Equal(create ? (Guid?)null : entry ? service.Entry.Id : service.Project.Id,
                entry ? submitted.EditingEntryId : submitted.EditingProjectId);
            if (entry) { local.EntryTitle = "Later unsaved task"; local.EntryBody = "Later unsaved body"; }
            else { local.ProjectTitle = "Later unsaved project"; local.ProjectDescription = "Later unsaved details"; }
            if (entry) service.CompleteEntry(); else service.CompleteProject();
            await first;
            Assert.Equal(entry ? "Later unsaved task" : "Later unsaved project", entry ? local.EntryTitle : local.ProjectTitle);
            Assert.True(entry ? local.HasEntryDraft : local.HasProjectDraft);
            var current = ReadWorkspaceRaw(local);
            Assert.Equal(entry ? service.Entry.Id : service.Project.Id, entry ? current.EditingEntryId : current.EditingProjectId);
            Assert.Equal(service.Project.Id, current.CurrentProjectId);
            if (create) Assert.Null(entry ? submitted.EditingEntryId : submitted.EditingProjectId);
            AssertWorkspaceCapturedRaw(local, original, input =>
            {
                Assert.Equal(submitted.CurrentProjectId, input.CurrentProjectId);
                Assert.Equal(submitted.EditingProjectId, input.EditingProjectId); Assert.Equal(submitted.EditingEntryId, input.EditingEntryId);
                Assert.Equal(submitted.ProjectTitle, input.ProjectTitle); Assert.Equal(submitted.ProjectDescription, input.ProjectDescription);
                Assert.Equal(submitted.EntryTitle, input.EntryTitle); Assert.Equal(submitted.EntryBody, input.EntryBody);
                Assert.Equal(submitted.EntryKind, input.EntryKind); Assert.Equal(submitted.IsCompleted, input.IsCompleted);
            });
            Assert.True(original.ReturnObserved); Assert.Same(first, original.ActualFullTask);
            if (entry)
            {
                if (discardFirst)
                {
                    local.DiscardEntryCommand.Execute(null);
                    Assert.Equal(("First committed task", "First body", WorkspaceEntryKind.Task, false),
                        (local.EntryTitle, local.EntryBody, local.EntryKind, local.IsCompleted));
                    Assert.False(local.HasEntryDraft);
                }
                Assert.True(local.HasSavedEntry); Assert.False(local.CanChooseKind);
                local.EntryTitle = "Second committed task"; local.EntryBody = "Second body"; local.IsCompleted = true;
                await local.SaveEntryCommand.ExecuteAsync(null);
                Assert.Equal(((Guid?)service.Entry.Id, service.Project.Id, WorkspaceEntryKind.Task, "Second committed task", "Second body", true), service.EntryArguments);
                Assert.Equal(2, service.EntrySaves); Assert.Equal(create ? 1 : 0, service.EntryCreations);
                local.EntryTitle = "Unsaved after second task"; local.DiscardEntryCommand.Execute(null);
                Assert.Equal(("Second committed task", "Second body", WorkspaceEntryKind.Task, true),
                    (local.EntryTitle, local.EntryBody, local.EntryKind, local.IsCompleted));
                Assert.False(local.HasEntryDraft);
            }
            else
            {
                if (discardFirst)
                {
                    local.DiscardProjectCommand.Execute(null);
                    Assert.Equal(("First committed project", "First details"), (local.ProjectTitle, local.ProjectDescription));
                    Assert.False(local.HasProjectDraft);
                }
                local.ProjectTitle = "Second committed project"; local.ProjectDescription = "Second details";
                await local.SaveProjectCommand.ExecuteAsync(null);
                Assert.Equal(((Guid?)service.Project.Id, "Second committed project", "Second details"), service.ProjectArguments);
                Assert.Equal(2, service.ProjectSaves); Assert.Equal(create ? 1 : 0, service.ProjectCreations);
                local.ProjectTitle = "Unsaved after second project"; local.DiscardProjectCommand.Execute(null);
                Assert.Equal(("Second committed project", "Second details"), (local.ProjectTitle, local.ProjectDescription));
                Assert.False(local.HasProjectDraft);
            }
            Assert.NotSame(original, local.LastSaveOperation); Assert.False(local.FormRecovery.HasCurrentCheckpoint);
            using var reopened = await FormWorkspaceAsync(service, entry);
            Assert.Equal(local.CurrentProject!.Id, reopened.CurrentProject!.Id);
            if (entry) Assert.Equal((local.EntryTitle, local.EntryBody, local.EntryKind, local.IsCompleted),
                (reopened.EntryTitle, reopened.EntryBody, reopened.EntryKind, reopened.IsCompleted));
            else Assert.Equal((local.ProjectTitle, local.ProjectDescription), (reopened.ProjectTitle, reopened.ProjectDescription));
        }
        finally { service.CompleteProject(); service.CompleteEntry(); await first; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalWorkspaceCreationReturnCannotAdoptIntoExplicitlyResetEditor(bool entry)
    {
        var service = new FormLocal { HoldProject = !entry, HoldEntry = entry };
        using var local = entry ? await FormWorkspaceAsync(service, false) : new LocalWorkspaceViewModel(service, new NoFiles());
        if (entry) { local.EntryKind = WorkspaceEntryKind.Task; local.EntryTitle = "Old submitted creation"; }
        else local.ProjectTitle = "Old submitted creation";
        var full = entry ? local.SaveEntryCommand.ExecuteAsync(null) : local.SaveProjectCommand.ExecuteAsync(null);
        try
        {
            await (entry ? service.EntryStarted.Task : service.ProjectStarted.Task).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var operation = local.LastSaveOperation!;
            if (entry) { local.DiscardEntryCommand.Execute(null); local.NewEntryCommand.Execute(null); local.EntryTitle = "New unrelated entry draft"; }
            else { local.DiscardProjectCommand.Execute(null); local.NewProjectCommand.Execute(null); local.ProjectTitle = "New unrelated project draft"; }
            var newer = ReadWorkspaceRaw(local); var newerStamp = WorkspaceInputStamp(local);
            if (entry) service.CompleteEntry(); else service.CompleteProject();
            await full;
            Assert.Equal(newerStamp.InputVersion, WorkspaceInputStamp(local).InputVersion); Assert.Equal(newer, ReadWorkspaceRaw(local));
            Assert.Null(entry ? newer.EditingEntryId : newer.EditingProjectId);
            Assert.Equal(entry ? "New unrelated entry draft" : "New unrelated project draft", entry ? local.EntryTitle : local.ProjectTitle);
            Assert.True(operation.ReturnObserved); Assert.Equal(1, service.ProjectSaves + service.EntrySaves);
            if (entry) { Assert.False(local.HasSavedEntry); local.DiscardEntryCommand.Execute(null); Assert.Equal(string.Empty, local.EntryTitle); }
            else { Assert.Null(local.CurrentProject); local.DiscardProjectCommand.Execute(null); Assert.Equal(string.Empty, local.ProjectTitle); }
        }
        finally { service.CompleteProject(); service.CompleteEntry(); await full; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalWorkspaceSameIdsAfterSelectionRoundtripDoNotCertifyOriginalEditor(bool entry)
    {
        var service = new FormLocal { HoldProject = !entry, HoldEntry = entry };
        using var local = await FormWorkspaceAsync(service, entry);
        if (entry) local.EntryTitle = "Old submitted task"; else local.ProjectTitle = "Old submitted project";
        var full = entry ? local.SaveEntryCommand.ExecuteAsync(null) : local.SaveProjectCommand.ExecuteAsync(null);
        try
        {
            await (entry ? service.EntryStarted.Task : service.ProjectStarted.Task).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var originalProject = local.CurrentProject;
            local.CurrentProject = new(Guid.NewGuid(), "Different project", "Different details", DateTime.UtcNow, DateTime.UtcNow);
            local.CurrentProject = originalProject;
            var newer = ReadWorkspaceRaw(local); var newerStamp = WorkspaceInputStamp(local);
            if (entry) service.CompleteEntry(); else service.CompleteProject();
            await full;
            Assert.Equal(newerStamp.InputVersion, WorkspaceInputStamp(local).InputVersion); Assert.Equal(newer, ReadWorkspaceRaw(local)); Assert.Same(originalProject, local.CurrentProject);
            if (entry) { local.DiscardEntryCommand.Execute(null); Assert.Equal("Original task", local.EntryTitle); }
            else { local.DiscardProjectCommand.Execute(null); Assert.Equal("Original project", local.ProjectTitle); }
            Assert.Equal(1, service.ProjectSaves + service.EntrySaves); Assert.True(local.LastSaveOperation!.ReturnObserved);
        }
        finally { service.CompleteProject(); service.CompleteEntry(); await full; }
    }

    [AvaloniaFact]
    public async Task LocalWorkspaceCaptureRefusalKeepsDirtyRawWithoutSubmittingAnEmptyPayload()
    {
        var service = new FormLocal(); using var local = await FormWorkspaceAsync(service, false);
        var previous = WorkspaceInputStamp(local); var oversized = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1);
        local.ProjectTitle = oversized; await local.SaveProjectCommand.ExecuteAsync(null);
        Assert.Same(oversized, local.ProjectTitle); Assert.True(local.HasProjectDraft); Assert.Same(previous, WorkspaceInputStamp(local));
        Assert.NotNull(local.FormCaptureFailure); Assert.NotNull(local.FirstFormCaptureFailure); Assert.Null(local.LastSaveOperation); Assert.Equal(0, service.ProjectSaves);
        local.ProjectTitle = "Explicit repaired project"; await local.SaveProjectCommand.ExecuteAsync(null);
        Assert.Null(local.FormCaptureFailure); Assert.NotNull(local.FirstFormCaptureFailure); Assert.False(local.HasProjectDraft);
        Assert.Equal(1, service.ProjectSaves); Assert.False(local.FormRecovery.HasCurrentCheckpoint);
    }

    [AvaloniaFact]
    public async Task LocalWorkspaceBusyRefusalDoesNotAdoptACompletedTaskAsSaveWork()
    {
        var service = new FormLocal { HoldRefresh = true }; using var local = new LocalWorkspaceViewModel(service, new NoFiles());
        var refresh = local.RefreshCommand.ExecuteAsync(null);
        try
        {
            await service.RefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(local.IsBusy); local.ProjectTitle = "Raw while refresh runs";
            var snapshot = WorkspaceInputStamp(local); await local.SaveProjectCommand.ExecuteAsync(null);
            Assert.Null(local.LastSaveOperation); Assert.Equal(0, service.ProjectSaves); Assert.Same(snapshot, WorkspaceInputStamp(local));
            Assert.Equal("Raw while refresh runs", local.ProjectTitle); Assert.True(local.HasProjectDraft);
        }
        finally { service.RefreshReturned.TrySetResult([service.Project]); await refresh; }
    }

    [AvaloniaFact]
    public async Task LocalMemoryParticipantsRemainOpenAtDirtyRealRootAndCloseOnlyAtAcceptedSeal()
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, new DeparturePreferences());
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop); var local = main.Workspace!.Local;
        Assert.Same(main.Profile.FormRecovery, main.LocalProfileForm); Assert.Same(local.FormRecovery, main.LocalWorkspaceForm);
        main.Profile.DisplayName = "Unresolved original name"; local.ProjectTitle = "Unresolved local project";
        InvokeDeparture(app, desktop); Assert.Null(DepartureField(app, "_shutdown"));
        Assert.True(main.Profile.IsDirty); Assert.True(local.HasProjectDraft); Assert.True(desktop.MainWindow!.IsEnabled);
        main.Profile.DisplayName = "Still admitted input"; local.ProjectTitle = "Still admitted project";
        Assert.Null(main.Profile.FormCaptureFailure); Assert.Null(local.FormCaptureFailure);
        Assert.False(main.LocalProfileForm.HasCurrentCheckpoint); Assert.False(main.LocalWorkspaceForm!.HasCurrentCheckpoint);
        main.Profile.DiscardCommand.Execute(null); local.DiscardProjectCommand.Execute(null);
        await AcceptLocalDepartureAtRealRootAsync(app, main, desktop);
        Assert.Throws<InvalidOperationException>(() => main.LocalProfileForm.AcceptOwnedInput(new LocalProfileRawForm("After seal", Currency.INR)));
        Assert.Throws<InvalidOperationException>(() => main.LocalWorkspaceForm.AcceptOwnedInput(new LocalWorkspaceRawForm(null, null, null, "", "", "", "", WorkspaceEntryKind.Note, false)));
        Assert.Null(main.Profile.LastSaveOperation); Assert.Null(local.LastSaveOperation);
    }

    [AvaloniaFact]
    public async Task LocalSaveAtRealRootMustReturnAndResolveNewerInputBeforeOriginalSeal()
    {
        var service = new FormLocal { HoldProject = true };
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, new DeparturePreferences(), local: service);
        var local = main.Workspace!.Local; await local.RefreshCommand.ExecuteAsync(null);
        local.ProjectChoice = service.Project; await local.OpenProjectCommand.ExecuteAsync(null);
        local.ProjectTitle = "Submitted root project"; var full = local.SaveProjectCommand.ExecuteAsync(null);
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop);
        try
        {
            await service.ProjectStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var operation = local.LastSaveOperation!; InvokeDeparture(app, desktop);
            Assert.Null(DepartureField(app, "_shutdown")); Assert.True(local.IsBusy); Assert.Same(full, operation.Frame.ActualFullTask);
            local.ProjectTitle = "Newer raw root project"; service.CompleteProject(); await full;
            InvokeDeparture(app, desktop); Assert.Null(DepartureField(app, "_shutdown")); Assert.Equal("Newer raw root project", local.ProjectTitle);
            Assert.True(local.HasProjectDraft); Assert.True(desktop.MainWindow!.IsEnabled); Assert.Equal(1, service.ProjectSaves);
            local.DiscardProjectCommand.Execute(null); Assert.Equal("Submitted root project", local.ProjectTitle);
            await AcceptLocalDepartureAtRealRootAsync(app, main, desktop);
            Assert.Same(service.LastProjectReturn, operation.Frame.ActualReturnedValue); Assert.True(operation.Frame.ActualFullTask!.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => local.FormRecovery.AcceptOwnedInput(new LocalWorkspaceRawForm(null, null, null, "After seal", "", "", "", WorkspaceEntryKind.Note, false)));
        }
        finally { service.CompleteProject(); await full; }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LocalBookkeepingConflictCannotAbandonAnAlreadyStartedProducerOrReplaceItsFirstError(bool workspace, bool fail)
    {
        // Inject an inconsistent public bookkeeping claim at the real busy publication.
        // It is explicitly not a producer, and must never replace the original admission task.
        var unrelated = PresentationSignal();
        var failure = new InvalidOperationException("Original service failed after bookkeeping conflict");
        if (!workspace)
        {
            var service = new FormProfiles { Hold = true }; using var profile = await FormProfileAsync(service);
            profile.DisplayName = "Retain submitted profile";
            PropertyChangedEventHandler observer = (_, change) =>
            {
                if (change.PropertyName == nameof(profile.IsSaving) && profile.IsSaving)
                    profile.FormRecovery.RetainActionTask(profile.LastSaveOperation!.Frame, unrelated.Task);
            };
            profile.PropertyChanged += observer;
            var full = profile.SaveCommand.ExecuteAsync(null); profile.PropertyChanged -= observer;
            try
            {
                await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                var operation = profile.LastSaveOperation!;
                Assert.Same(full, operation.ActualFullTask); Assert.NotSame(unrelated.Task, full);
                Assert.NotNull(operation.BookkeepingFailure); Assert.Same(operation.BookkeepingFailure, profile.FormBookkeepingFailure);
                var admission = (OperationAdmission)typeof(LocalProfileViewModel).GetField("_operations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(profile)!;
                var drain = admission.CloseAdmission(); Assert.False(drain.IsCompleted);
                if (fail) service.Returned.TrySetException(failure); else service.Complete();
                await full; await drain.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                Assert.False(unrelated.Task.IsCompleted); Assert.Same(full, operation.ActualFullTask);
                if (fail) { Assert.Same(failure, operation.FirstFailure); Assert.Same(service.Returned.Task, operation.FirstFailureReceiver); Assert.False(operation.ReturnObserved); }
                else { Assert.True(operation.ReturnObserved); Assert.Same(service.LastReturned, operation.ActualReturnedValue); Assert.Null(operation.FirstFailure); }
                Assert.Equal("Retain submitted profile", profile.DisplayName);
                Assert.Equal(fail ? "Original local name" : "Retain submitted profile", profile.SavedDisplayName);
                Assert.Equal(fail, profile.IsDirty); Assert.NotNull(profile.OperationFailure);
                Assert.Equal(1, service.Saves); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
            }
            finally { service.Complete(); unrelated.TrySetResult(); await full; }
        }
        else
        {
            var service = new FormLocal { HoldProject = true }; using var local = await FormWorkspaceAsync(service, false);
            local.ProjectTitle = "Retain submitted project";
            PropertyChangedEventHandler observer = (_, change) =>
            {
                if (change.PropertyName == nameof(local.IsBusy) && local.IsBusy)
                    local.FormRecovery.RetainActionTask(local.LastSaveOperation!.Frame, unrelated.Task);
            };
            local.PropertyChanged += observer;
            var full = local.SaveProjectCommand.ExecuteAsync(null); local.PropertyChanged -= observer;
            try
            {
                await service.ProjectStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                var operation = local.LastSaveOperation!;
                Assert.Same(full, operation.ActualFullTask); Assert.NotSame(unrelated.Task, full);
                Assert.NotNull(operation.BookkeepingFailure); Assert.Same(operation.BookkeepingFailure, local.FormBookkeepingFailure);
                var admission = (OperationAdmission)typeof(LocalWorkspaceViewModel).GetField("_operations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(local)!;
                var drain = admission.CloseAdmission(); Assert.False(drain.IsCompleted);
                if (fail) service.ProjectReturned.TrySetException(failure); else service.CompleteProject();
                await full; await drain.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                Assert.False(unrelated.Task.IsCompleted); Assert.Same(full, operation.ActualFullTask);
                if (fail) { Assert.Same(failure, operation.FirstFailure); Assert.Same(service.ProjectReturned.Task, operation.FirstFailureReceiver); Assert.False(operation.ReturnObserved); }
                else { Assert.True(operation.ReturnObserved); Assert.Same(service.LastProjectReturn, operation.ActualReturnedValue); Assert.Null(operation.FirstFailure); }
                Assert.Equal("Retain submitted project", local.ProjectTitle); Assert.Equal(fail, local.HasProjectDraft);
                Assert.NotNull(local.OperationFailure);
                Assert.Equal(1, service.ProjectSaves); Assert.False(local.FormRecovery.HasCurrentCheckpoint);
            }
            finally { service.CompleteProject(); unrelated.TrySetResult(); await full; }
        }
    }

    [AvaloniaTheory]
    [InlineData("name")]
    [InlineData("currency")]
    [InlineData("both")]
    [InlineData("equal-feedback")]
    public async Task LocalProfileDiscardKeepsCurrentPositiveAndEqualNotificationPolicy(string input)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        var restored = Aquavelle.UI.Localization.AppText.Get("ui.your.saved.preferences.are.restored.in.the.editor");
        profile.DisplayName = input == "currency" ? service.Initial.DisplayName : "Draft name";
        profile.PreferredCurrency = input == "name" ? service.Initial.PreferredCurrency : Currency.EUR;
        profile.ValidationTarget = input == "equal-feedback" ? string.Empty : "Before";
        profile.SaveMessage = input == "equal-feedback" ? restored : "Before";
        var nameChanging = 0; var currencyChanging = 0; var feedbackChanged = 0;
        PropertyChangingEventHandler changing = (_, e) =>
        { if (e.PropertyName == nameof(profile.DisplayName)) nameChanging++; if (e.PropertyName == nameof(profile.PreferredCurrency)) currencyChanging++; };
        PropertyChangedEventHandler changed = (_, e) =>
        { if (e.PropertyName is nameof(profile.ValidationTarget) or nameof(profile.SaveMessage)) feedbackChanged++; };
        profile.PropertyChanging += changing; profile.PropertyChanged += changed;
        try { profile.DiscardCommand.Execute(null); }
        finally { profile.PropertyChanging -= changing; profile.PropertyChanged -= changed; }
        Assert.Equal(service.Initial.DisplayName, profile.DisplayName); Assert.Equal(service.Initial.PreferredCurrency, profile.PreferredCurrency);
        AssertProfileSnapshot(profile, snapshot =>
        {
            Assert.Equal(profile.DisplayName, snapshot.ImmutablePayload.ImmutableRawInput.DisplayName);
            Assert.Equal(profile.PreferredCurrency, snapshot.ImmutablePayload.ImmutableRawInput.PreferredCurrency);
        });
        Assert.Equal(input == "currency" ? 0 : 1, nameChanging); Assert.Equal(input == "name" ? 0 : 1, currencyChanging);
        Assert.Equal(input == "equal-feedback" ? 0 : 2, feedbackChanged);
        Assert.False(profile.IsDirty); Assert.False(profile.DiscardCommand.CanExecute(null));
        Assert.Equal(string.Empty, profile.ValidationTarget); Assert.Equal(restored, profile.SaveMessage);
        Assert.Equal(0, service.Saves); Assert.Null(profile.LastSaveOperation); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
        // A refused, already-clean reset emits no additional field or feedback notification.
        var clean = ProfileInputStamp(profile);
        profile.DiscardCommand.Execute(null); Assert.Same(clean, ProfileInputStamp(profile));
    }

    [AvaloniaTheory]
    [InlineData("DisplayName.Changing")]
    [InlineData("DisplayName.Changed")]
    [InlineData("PreferredCurrency.Changing")]
    [InlineData("PreferredCurrency.Changed")]
    [InlineData("IsDirty.Changed")]
    [InlineData("CanExecute")]
    [InlineData("ValidationTarget.Changing")]
    [InlineData("ValidationTarget.Changed")]
    [InlineData("SaveMessage.Changing")]
    [InlineData("SaveMessage.Changed")]
    public async Task LocalProfileDiscardDoesNotOverwriteNewRawOrFeedbackAtActualCallback(string boundary)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Draft name"; profile.PreferredCurrency = Currency.EUR;
        profile.ValidationTarget = "Before"; profile.SaveMessage = "Before";
        object? later = null; var fired = false;
        var detach = ObserveProfileDiscardBoundary(profile, boundary, () =>
        {
            fired = true; profile.DisplayName = "Later raw name"; profile.PreferredCurrency = Currency.USD;
            profile.ValidationTarget = "Later target"; profile.SaveMessage = "Later feedback";
            later = ProfileInputStamp(profile);
        });
        try { profile.DiscardCommand.Execute(null); }
        finally { detach(); }
        Assert.True(fired); Assert.Equal("Later raw name", profile.DisplayName); Assert.Equal(Currency.USD, profile.PreferredCurrency);
        Assert.Same(later, ProfileInputStamp(profile)); Assert.Equal("Later target", profile.ValidationTarget);
        Assert.Equal("Later feedback", profile.SaveMessage); Assert.True(profile.IsDirty);
        Assert.Equal(service.Initial.DisplayName, profile.SavedDisplayName); Assert.Equal(0, service.Saves);
        Assert.Null(profile.LastSaveOperation); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
    }

    [AvaloniaTheory]
    [InlineData("DisplayName.Changing")]
    [InlineData("PreferredCurrency.Changed")]
    public async Task LocalProfileDiscardRejectsRawABAIncludingEqualReturnedTuple(string boundary)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Draft name"; profile.PreferredCurrency = Currency.EUR;
        profile.ValidationTarget = "Before"; profile.SaveMessage = "Before";
        object? later = null; string? expectedName = null; var expectedCurrency = Currency.INR; var fired = false;
        var detach = ObserveProfileDiscardBoundary(profile, boundary, () =>
        {
            fired = true; expectedName = profile.DisplayName; expectedCurrency = profile.PreferredCurrency;
            var originalRaw = ProfileInputStamp(profile);
            profile.DisplayName = "Transient raw name"; profile.DisplayName = expectedName!;
            later = ProfileInputStamp(profile);
            Assert.True(ProfileInputStamp(profile).InputVersion > originalRaw.InputVersion);
        });
        try { profile.DiscardCommand.Execute(null); }
        finally { detach(); }
        Assert.True(fired); Assert.Equal(expectedName, profile.DisplayName); Assert.Equal(expectedCurrency, profile.PreferredCurrency);
        Assert.Same(later, ProfileInputStamp(profile)); Assert.Equal("Before", profile.ValidationTarget); Assert.Equal("Before", profile.SaveMessage);
        Assert.Equal(0, service.Saves); Assert.Null(profile.LastSaveOperation);
    }

    [AvaloniaTheory]
    [InlineData("DisplayName.Changing")]
    [InlineData("DisplayName.Changed")]
    public async Task LocalProfileNestedDiscardOwnsItsExactResetAndCompletion(string boundary)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Draft name"; profile.PreferredCurrency = Currency.EUR; profile.SaveMessage = "Before";
        object? nested = null; var fired = false; var completedMessages = 0;
        PropertyChangedEventHandler message = (_, e) => { if (e.PropertyName == nameof(profile.SaveMessage)) completedMessages++; };
        profile.PropertyChanged += message;
        var detach = ObserveProfileDiscardBoundary(profile, boundary, () =>
        { fired = true; profile.DiscardCommand.Execute(null); nested = ProfileInputStamp(profile); });
        try { profile.DiscardCommand.Execute(null); }
        finally { detach(); profile.PropertyChanged -= message; }
        Assert.True(fired); Assert.Same(nested, ProfileInputStamp(profile)); Assert.False(profile.IsDirty);
        Assert.Equal(service.Initial.DisplayName, profile.DisplayName); Assert.Equal(service.Initial.PreferredCurrency, profile.PreferredCurrency);
        Assert.Equal(1, completedMessages); Assert.Equal(0, service.Saves); Assert.Null(profile.LastSaveOperation);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalProfileNestedSaveRetainsActualTasksKnownBaselineAndLaterRaw(bool equalBaseline)
    {
        var service = new FormProfiles { Hold = true }; using var profile = await FormProfileAsync(service);
        var submittedName = equalBaseline ? "  " + service.Initial.DisplayName + "  " : "Nested committed name";
        var submittedCurrency = equalBaseline ? service.Initial.PreferredCurrency : Currency.EUR;
        profile.DisplayName = submittedName; profile.PreferredCurrency = submittedCurrency; profile.SaveMessage = "Before";
        Task? full = null; Exception? first = null; var fired = false;
        var detach = ObserveProfileDiscardBoundary(profile, "DisplayName.Changing", () =>
        { fired = true; full = profile.SaveCommand.ExecuteAsync(null); });
        try
        {
            profile.DiscardCommand.Execute(null);
            await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var operation = Assert.IsType<LocalProfileViewModel.ProfileSaveOperation>(profile.LastSaveOperation);
            Assert.True(fired); Assert.NotNull(full); Assert.Same(full, operation.ActualFullTask); Assert.False(full!.IsCompleted);
            Assert.Equal((submittedName, submittedCurrency), service.Arguments);
            Assert.Equal(submittedName, profile.DisplayName); Assert.Equal(submittedCurrency, profile.PreferredCurrency);
            profile.DisplayName = "Later after nested save"; profile.PreferredCurrency = Currency.USD;
            var later = ProfileInputStamp(profile);
            service.Complete(); await full;
            Assert.True(operation.ReturnObserved); Assert.Same(service.Returned.Task, operation.OriginalServiceTask);
            Assert.Same(service.LastReturned, operation.ActualReturnedValue); Assert.Same(full, operation.Frame.ActualFullTask);
            Assert.Equal(submittedName.Trim(), profile.SavedDisplayName); Assert.Equal("Later after nested save", profile.DisplayName);
            Assert.Equal(Currency.USD, profile.PreferredCurrency); Assert.Equal(later.InputVersion, ProfileInputStamp(profile).InputVersion);
            Assert.True(profile.IsDirty); Assert.Equal(1, service.Saves);
            detach(); detach = () => { };
            profile.DiscardCommand.Execute(null);
            Assert.Equal(submittedName.Trim(), profile.DisplayName); Assert.Equal(submittedCurrency, profile.PreferredCurrency);
            Assert.False(profile.IsDirty); Assert.Equal(1, service.Saves); Assert.Null(operation.FirstFailure);
        }
        catch (Exception error) { first = error; }
        finally
        {
            // Capture actual already-admitted work before releasing the gate. A failure in the
            // synchronous callback/assertion must still join every original producer/child.
            var operation = profile.LastSaveOperation;
            var command = profile.SaveCommand.ExecutionTask;
            service.Complete();
            var failures = new PresentationCleanup(first); var joined = new HashSet<Task>();
            async Task Join(Task? actual)
            {
                if (actual is null || !joined.Add(actual)) return;
                try { await actual; }
                catch (Exception error)
                { if (!ReferenceEquals(error, first)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            await Join(full); await Join(operation?.ActualFullTask); await Join(command);
            // Original child identities can become available only after the producer starts.
            await Join(operation?.ActualServiceTask); await Join(operation?.OriginalServiceTask);
            failures.Attempt(detach); failures.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData("invalid-before")]
    [InlineData("invalid-changing")]
    [InlineData("closed-before")]
    [InlineData("closed-changing")]
    public async Task LocalProfileDiscardPreservesCaptureFailureAndExplicitRecovery(string scenario)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Draft name"; profile.PreferredCurrency = Currency.EUR;
        profile.ValidationTarget = "Before"; profile.SaveMessage = "Before";
        var original = ProfileInputStamp(profile); Exception? prior = null; var fired = false;
        Action detach = () => { };
        if (scenario == "invalid-before")
        { profile.DisplayName = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); prior = profile.FormCaptureFailure; }
        else if (scenario == "closed-before") profile.FormRecovery.CloseInput();
        else detach = ObserveProfileDiscardBoundary(profile, "DisplayName.Changing", () =>
        {
            fired = true;
            if (scenario == "invalid-changing") profile.DisplayName = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1);
            else profile.FormRecovery.CloseInput();
        });
        try { profile.DiscardCommand.Execute(null); }
        finally { detach(); }
        if (scenario == "invalid-before")
        {
            Assert.NotNull(prior); Assert.Same(prior, profile.FirstFormCaptureFailure); Assert.Null(profile.FormCaptureFailure);
            Assert.Equal(service.Initial.DisplayName, profile.DisplayName); Assert.Equal(service.Initial.PreferredCurrency, profile.PreferredCurrency);
            Assert.False(profile.IsDirty);
        }
        else
        {
            Assert.Equal(scenario.EndsWith("changing", StringComparison.Ordinal), fired);
            Assert.NotNull(profile.FormCaptureFailure); Assert.Same(profile.FormCaptureFailure, profile.FirstFormCaptureFailure);
            Assert.Same(original, ProfileInputStamp(profile));
            Assert.Equal(scenario == "invalid-changing" ? RawFormSnapshotLimits.MaximumFieldCodeUnits + 1 : "Draft name".Length, profile.DisplayName.Length);
            Assert.Equal(Currency.EUR, profile.PreferredCurrency); Assert.True(profile.IsDirty);
            Assert.Equal("Before", profile.ValidationTarget); Assert.Equal("Before", profile.SaveMessage);
        }
        Assert.Equal(0, service.Saves); Assert.Null(profile.LastSaveOperation); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
    }

    [AvaloniaTheory]
    [InlineData("DisplayName.Changing", false)]
    [InlineData("DisplayName.Changed", true)]
    [InlineData("IsDirty.Changed", false)]
    [InlineData("CanExecute", true)]
    [InlineData("SaveMessage.Changing", false)]
    public async Task LocalProfileDiscardStopsAtActualSealOrDispose(string boundary, bool dispose)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Draft name"; profile.PreferredCurrency = Currency.EUR;
        profile.ValidationTarget = "Before"; profile.SaveMessage = "Before";
        object? stopped = null; string? name = null; var currency = Currency.INR; string? message = null; string? target = null; var fired = false;
        var detach = ObserveProfileDiscardBoundary(profile, boundary, () =>
        {
            fired = true; stopped = ProfileInputStamp(profile); name = profile.DisplayName; currency = profile.PreferredCurrency;
            message = profile.SaveMessage; target = profile.ValidationTarget;
            if (dispose) profile.Dispose(); else profile.SealInteractiveAdmission();
        });
        try { profile.DiscardCommand.Execute(null); }
        finally { detach(); }
        Assert.True(fired); Assert.Same(stopped, ProfileInputStamp(profile)); Assert.Equal(name, profile.DisplayName);
        Assert.Equal(currency, profile.PreferredCurrency); Assert.Equal(message, profile.SaveMessage); Assert.Equal(target, profile.ValidationTarget);
        Assert.False(profile.DiscardCommand.CanExecute(null)); Assert.Equal(0, service.Saves); Assert.Null(profile.LastSaveOperation);
    }

    [AvaloniaTheory]
    [InlineData("DisplayName.Changing")]
    [InlineData("PreferredCurrency.Changed")]
    [InlineData("CanExecute")]
    [InlineData("SaveMessage.Changing")]
    public async Task LocalProfileDiscardRetainsOriginalNotificationFailureAndCanBeExplicitlyRetried(string boundary)
    {
        var service = new FormProfiles(); using var profile = await FormProfileAsync(service);
        profile.DisplayName = "Draft name"; profile.PreferredCurrency = Currency.EUR;
        profile.ValidationTarget = "Before"; profile.SaveMessage = "Before";
        var failure = new IOException("Original Discard observer failure"); var fired = false;
        var detach = ObserveProfileDiscardBoundary(profile, boundary, () => { fired = true; throw failure; });
        try { Assert.Same(failure, Assert.Throws<IOException>(() => profile.DiscardCommand.Execute(null))); }
        finally { detach(); }
        Assert.True(fired); Assert.Equal(0, service.Saves); Assert.Null(profile.LastSaveOperation);
        // Only a fresh explicit action after the listener is removed owns the following reset.
        profile.DisplayName = "Explicit retry draft"; profile.DiscardCommand.Execute(null);
        Assert.Equal(service.Initial.DisplayName, profile.DisplayName); Assert.Equal(service.Initial.PreferredCurrency, profile.PreferredCurrency);
        Assert.False(profile.IsDirty); Assert.Null(profile.FormCaptureFailure);
    }

    private static Action ObserveProfileDiscardBoundary(LocalProfileViewModel profile, string boundary, Action callback)
    {
        var fired = false;
        void Enter() { if (fired) return; fired = true; callback(); }
        PropertyChangingEventHandler changing = (_, e) => { if (boundary == e.PropertyName + ".Changing") Enter(); };
        PropertyChangedEventHandler changed = (_, e) => { if (boundary == e.PropertyName + ".Changed") Enter(); };
        EventHandler canExecute = (_, _) => { if (boundary == "CanExecute") Enter(); };
        profile.PropertyChanging += changing; profile.PropertyChanged += changed; profile.DiscardCommand.CanExecuteChanged += canExecute;
        return () =>
        { profile.PropertyChanging -= changing; profile.PropertyChanged -= changed; profile.DiscardCommand.CanExecuteChanged -= canExecute; };
    }

    // Test-owned synchronous readers assert value facts without retaining raw/snapshot aliases.
    // A failed assertion remains an actual held borrow, never an automatic final-use claim.
    private static FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp WorkspaceInputStamp(LocalWorkspaceViewModel vm)
    {
        Assert.True(vm.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static LocalWorkspaceViewModel.LocalWorkspaceSaveValues ReadWorkspaceRaw(LocalWorkspaceViewModel vm)
    {
        var reader = new object(); var recovery = vm.FormRecovery;
        Assert.True(recovery.TryBorrowCurrentSnapshot(vm, reader, out var borrow));
        LocalWorkspaceViewModel.LocalWorkspaceSaveValues values;
        try
        {
            var input = borrow!.Snapshot.ImmutablePayload.ImmutableRawInput;
            values = new(input.CurrentProjectId, input.EditingProjectId, input.EditingEntryId,
                input.ProjectTitle, input.ProjectDescription, input.EntryTitle, input.EntryBody, input.EntryKind, input.IsCompleted);
        }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, vm, reader)); return values;
    }
    private static void AssertWorkspaceCapturedRaw(LocalWorkspaceViewModel vm,
        LocalWorkspaceViewModel.LocalSaveOperation original, Action<LocalWorkspaceRawForm> assertion)
    {
        var reader = new object(); var recovery = vm.FormRecovery;
        Assert.True(recovery.TryBorrowCapturedSnapshot(original.Frame, vm, reader, out var borrow));
        try { assertion(borrow!.Snapshot.ImmutablePayload.ImmutableRawInput); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, vm, reader));
    }
    private static FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp ProfileInputStamp(LocalProfileViewModel profile)
    {
        Assert.True(profile.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static void AssertProfileSnapshot(LocalProfileViewModel profile, Action<FormRecoverySnapshot<LocalProfileRawForm>> assertion)
    {
        var reader = new object(); var recovery = profile.FormRecovery;
        Assert.True(recovery.TryBorrowCurrentSnapshot(profile, reader, out var borrow));
        try { assertion(borrow!.Snapshot); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, profile, reader));
    }
    private static void AssertProfileCapturedRaw(LocalProfileViewModel profile,
        LocalProfileViewModel.ProfileSaveOperation original, Action<LocalProfileRawForm> assertion)
    {
        var reader = new object(); var recovery = profile.FormRecovery;
        Assert.True(recovery.TryBorrowCapturedSnapshot(original.Frame, profile, reader, out var borrow));
        try { assertion(borrow!.Snapshot.ImmutablePayload.ImmutableRawInput); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, profile, reader));
    }

    private static async Task<LocalProfileViewModel> FormProfileAsync(FormProfiles service)
    {
        var profile = new LocalProfileViewModel(new ShellLifetimeAppInfo(), new FormInitialization(), service,
            new ShellLifetimeAccessibility(), NullLogger<LocalProfileViewModel>.Instance);
        await profile.InitializeCommand.ExecuteAsync(null); return profile;
    }
    private static async Task<LocalWorkspaceViewModel> FormWorkspaceAsync(FormLocal service, bool entry)
    {
        var local = new LocalWorkspaceViewModel(service, new NoFiles());
        await local.RefreshCommand.ExecuteAsync(null); local.ProjectChoice = service.Project; await local.OpenProjectCommand.ExecuteAsync(null);
        if (entry) { local.EntryChoice = service.Entry; await local.EditEntryCommand.ExecuteAsync(null); }
        Assert.False(local.HasProjectDraft); Assert.False(local.HasEntryDraft); return local;
    }
    private sealed class FormInitialization : IDatabaseInitializationService
    { public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask; }
    private sealed class FormProfiles : ILocalProfileService
    {
        public bool Hold { get; init; }
        public AppProfileDto Initial { get; } = new(Guid.NewGuid(), "Original local name", Currency.INR, DateTime.UtcNow);
        public TaskCompletionSource Started { get; } = PresentationSignal();
        public TaskCompletionSource<AppProfileDto> Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public (string, Currency) Arguments { get; private set; }
        public int Saves { get; private set; } public AppProfileDto? LastReturned { get; private set; }
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(LastReturned ?? Initial);
        public Task<AppProfileDto> SaveAsync(string name, Currency currency, CancellationToken ct = default)
        {
            Saves++; Arguments = (name, currency); Started.TrySetResult();
            if (Hold && Saves == 1) return Returned.Task;
            LastReturned = Initial with { DisplayName = name.Trim(), PreferredCurrency = currency };
            return Task.FromResult(LastReturned!);
        }
        public void Complete()
        {
            LastReturned ??= Initial with { DisplayName = Arguments.Item1?.Trim() ?? "", PreferredCurrency = Arguments.Item2 };
            Returned.TrySetResult(LastReturned);
        }
    }
    private sealed class FormLocal : ILocalWorkspaceService
    {
        public LocalProjectDto Project { get; private set; } = new(Guid.NewGuid(), "Original project", "Original details", DateTime.UtcNow, DateTime.UtcNow);
        public WorkspaceEntryDto Entry { get; private set; }
        public FormLocal() => Entry = new(Guid.NewGuid(), Project.Id, WorkspaceEntryKind.Task, "Original task", "Original body", false, DateTime.UtcNow, DateTime.UtcNow);
        public bool HoldProject { get; init; } public bool HoldEntry { get; init; } public bool HoldRefresh { get; init; }
        public TaskCompletionSource ProjectStarted { get; } = PresentationSignal();
        public TaskCompletionSource EntryStarted { get; } = PresentationSignal();
        public TaskCompletionSource RefreshStarted { get; } = PresentationSignal();
        public TaskCompletionSource<LocalProjectDto> ProjectReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<WorkspaceEntryDto> EntryReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IReadOnlyList<LocalProjectDto>> RefreshReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public (Guid?, string, string) ProjectArguments { get; private set; }
        public (Guid?, Guid, WorkspaceEntryKind, string, string, bool) EntryArguments { get; private set; }
        public int ProjectSaves { get; private set; } public int EntrySaves { get; private set; }
        public int ProjectCreations { get; private set; } public int EntryCreations { get; private set; }
        public LocalProjectDto? LastProjectReturn { get; private set; } public WorkspaceEntryDto? LastEntryReturn { get; private set; }
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
        { RefreshStarted.TrySetResult(); return HoldRefresh ? RefreshReturned.Task : Task.FromResult<IReadOnlyList<LocalProjectDto>>([Project]); }
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
        {
            ProjectSaves++; if (id is null) ProjectCreations++;
            ProjectArguments = (id, title, description); ProjectStarted.TrySetResult();
            if (HoldProject && ProjectSaves == 1) return ProjectReturned.Task;
            LastProjectReturn = Project with { Title = title.Trim(), Description = description.Trim() };
            Project = LastProjectReturn; return Task.FromResult(LastProjectReturn);
        }
        public void CompleteProject()
        {
            LastProjectReturn ??= Project with { Title = ProjectArguments.Item2?.Trim() ?? Project.Title, Description = ProjectArguments.Item3?.Trim() ?? Project.Description };
            Project = LastProjectReturn; ProjectReturned.TrySetResult(LastProjectReturn);
        }
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid id, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([Entry]);
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid project, WorkspaceEntryKind kind, string title, string body, bool completed, CancellationToken ct = default)
        {
            EntrySaves++; if (id is null) EntryCreations++;
            EntryArguments = (id, project, kind, title, body, completed); EntryStarted.TrySetResult();
            if (HoldEntry && EntrySaves == 1) return EntryReturned.Task;
            LastEntryReturn = Entry with { Title = title.Trim(), Body = body.Trim(), Kind = kind, IsCompleted = completed };
            Entry = LastEntryReturn; return Task.FromResult(LastEntryReturn);
        }
        public void CompleteEntry()
        {
            LastEntryReturn ??= Entry with { Title = EntryArguments.Item4?.Trim() ?? Entry.Title, Body = EntryArguments.Item5?.Trim() ?? Entry.Body,
                Kind = EntryArguments.Item3, IsCompleted = EntryArguments.Item6 };
            Entry = LastEntryReturn; EntryReturned.TrySetResult(LastEntryReturn);
        }
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid id, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid id, string name, string type, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid id, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
