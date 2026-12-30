// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Profile;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Features.Connected;

// Source definitions only. These use the actual Product entry and supplied Framework session;
// returned/faulted synthetic services do not establish SQLite cancellation/commit authority.
public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task LocalProfileSuccessiveActualSavesKeepOneAcknowledgedInputAndOneLiveGraph()
    {
        var service = new BoundedProfiles(); using var profile = await BoundedProfileAsync(service);
        LocalProfileViewModel.ProfileSaveOperation? previous = null;
        for (var index = 0; index < 24; index++)
        {
            var name = "Saved profile " + index; profile.DisplayName = name;
            var full = profile.SaveCommand.ExecuteAsync(null); await full;
            var current = profile.LastSaveOperation!;
            Assert.Same(full, current.ActualFullTask); Assert.Same(full, current.Frame.ActualFullTask);
            Assert.Same(current.ActualReturnedValue, current.OriginalServiceTask!.GetAwaiter().GetResult());
            Assert.Same(current.ActualReturnedValue, current.ActualServiceTask!.GetAwaiter().GetResult());
            Assert.NotNull(current.SavedBaselineAcknowledgement);
            Assert.Equal(1, profile.FormRecovery.ChargedCustodyFrames);
            Assert.InRange(profile.ProfileRetentionScope.AcknowledgedHistoryCount, 0, 1);
            Assert.True(current.InputReadReturned); Assert.Null(current.InputReadBorrow); Assert.Null(current.InputReadFailure);
            Assert.Equal(name, profile.SavedDisplayName); Assert.False(profile.IsDirty);
            if (previous is not null)
            {
                Assert.NotNull(previous.RetirementReceipt);
                Assert.Throws<InvalidOperationException>(() => { _ = previous.Frame.ActualFullTask; });
                Assert.Equal(1, profile.ProfileRetentionScope.AcknowledgedHistoryCount);
                AssertProfileSnapshot(profile, snapshot => Assert.Equal(previous.SubmittedValues!.DisplayName,
                    Assert.Single(snapshot.ImmutablePayload.Submissions).ImmutableInput.DisplayName));
            }
            previous = current;
        }
        Assert.Equal(24, service.Saves); Assert.False(profile.FormRecovery.HasCurrentCheckpoint);
    }

    [AvaloniaFact]
    public async Task LocalProfileUnknownPredecessorRemainsChargedWhileSuccessfulSuccessorsRetire()
    {
        var unknown = new InvalidOperationException("The original storage outcome was not acknowledged");
        var service = new BoundedProfiles { FailureAt = index => index == 1 ? unknown : null };
        using var profile = await BoundedProfileAsync(service);
        profile.DisplayName = "Unknown predecessor"; await profile.SaveCommand.ExecuteAsync(null);
        var original = profile.LastSaveOperation!;
        Assert.True(original.ActualFullTask!.IsCompletedSuccessfully); // Presentation catch is not domain resolution.
        for (var index = 0; index < 20; index++)
        { profile.DisplayName = "Later saved " + index; await profile.SaveCommand.ExecuteAsync(null); }
        Assert.Equal(21, service.Saves); Assert.Equal(2, profile.FormRecovery.ChargedCustodyFrames);
        Assert.Null(original.RetirementReceipt); Assert.False(original.ReturnObserved);
        Assert.Same(unknown, original.Frame.FirstFailure);
        Assert.Same(original.OriginalServiceTask, original.Frame.FirstFailureReceiver);
        Assert.Equal(1, profile.ProfileRetentionScope.AcknowledgedHistoryCount);
        AssertProfileSnapshot(profile, snapshot => Assert.Equal("Later saved 18",
            Assert.Single(snapshot.ImmutablePayload.Submissions).ImmutableInput.DisplayName));
        AssertProfileCapturedRaw(profile, original, raw => Assert.Equal("Unknown predecessor", raw.DisplayName));
        Assert.Equal("Unknown predecessor", original.SubmittedValues!.DisplayName);
    }

    [AvaloniaFact]
    public async Task LocalProfileSixteenUnknownSavesRefuseBeforeNewReceiverButKeepRawEditingAvailable()
    {
        var failures = new List<Exception>();
        var service = new BoundedProfiles { FailureAt = _ =>
        { var error = new InvalidOperationException("Original unresolved save"); failures.Add(error); return error; } };
        using var profile = await BoundedProfileAsync(service);
        for (var index = 0; index < 16; index++)
        { profile.DisplayName = "Unresolved " + index; await profile.SaveCommand.ExecuteAsync(null); }
        var original = profile.LastSaveOperation!; var originalFrame = original.Frame;
        var submittedVersion = ProfileInputStamp(profile).InputVersion;
        Assert.Equal(0, profile.ProfileRetentionScope.AcknowledgedHistoryCount);
        Assert.False(profile.FormRecovery.TryBorrowCurrentSnapshot(profile, new object(), out _));
        Assert.Throws<InvalidOperationException>(() => profile.FormRecovery.Current);
        Assert.Equal(16, service.Saves); Assert.Equal(16, profile.FormRecovery.ChargedCustodyFrames);
        for (var index = 0; index < 64; index++)
        {
            profile.DisplayName = "  Still editable " + index + "  ";
            profile.PreferredCurrency = index % 2 == 0 ? Currency.EUR : Currency.USD;
            await profile.SaveCommand.ExecuteAsync(null);
            Assert.Same(original, profile.LastSaveOperation); Assert.Same(originalFrame, original.Frame);
            Assert.Equal(Aquavelle.UI.Localization.AppText.Get("ui.local.profile.save.custody.full"), profile.SaveMessage);
            Assert.NotEqual(Aquavelle.UI.Localization.AppText.Get("retry"), profile.SaveMessage);
            Assert.True(ProfileInputStamp(profile).InputVersion > submittedVersion);
            Assert.Equal("Unresolved 15", original.SubmittedValues!.DisplayName);
            Assert.True(original.InputReadReturned); Assert.Null(original.InputReadBorrow);
        }
        Assert.Equal(16, service.Saves); Assert.Equal(16, profile.FormRecovery.ChargedCustodyFrames);
        Assert.Equal(16, profile.ProfileRetentionScope.ChargedCustodyFrames);
        Assert.Equal(0, profile.ProfileRetentionScope.AcknowledgedHistoryCount);
        Assert.Null(profile.FormCaptureFailure); Assert.Null(profile.FormBookkeepingFailure);
        Assert.Same(failures[^1], original.Frame.FirstFailure); Assert.Null(original.RetirementReceipt);
        profile.DiscardCommand.Execute(null); // An editor reset grants no unknown-outcome acknowledgement.
        Assert.Equal(16, profile.FormRecovery.ChargedCustodyFrames); Assert.Equal(16, service.Saves);
        Assert.Null(original.RetirementReceipt);
    }

    [AvaloniaFact]
    public async Task LocalProfileReturnedStorageAndReleasedSavingDoNotAcknowledgeFaultedFullPostlude()
    {
        var service = new BoundedProfiles(); using var profile = await BoundedProfileAsync(service);
        var failure = new InvalidOperationException("Original Saving Changed failure"); var fired = false;
        PropertyChangedEventHandler notice = (_, change) =>
        {
            if (!fired && change.PropertyName == nameof(profile.IsSaving) && !profile.IsSaving)
            { fired = true; throw failure; }
        };
        profile.PropertyChanged += notice; profile.DisplayName = "Committed before UI cleanup";
        var full = profile.SaveCommand.ExecuteAsync(null);
        try { Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(async () => await full)); }
        finally { profile.PropertyChanged -= notice; }
        var original = profile.LastSaveOperation!;
        Assert.True(original.ReturnObserved); Assert.NotNull(original.SavedBaselineAcknowledgement);
        Assert.True(original.SavingReleased); Assert.Same(failure, original.Frame.FirstFailure);
        Assert.True(original.ActualFullTask!.IsFaulted); Assert.Equal("Committed before UI cleanup", profile.SavedDisplayName);
        profile.DisplayName = "A separate deliberate save"; await profile.SaveCommand.ExecuteAsync(null);
        Assert.Equal(2, service.Saves); Assert.Equal(2, profile.FormRecovery.ChargedCustodyFrames);
        Assert.Null(original.RetirementReceipt); Assert.Same(failure, original.Frame.FirstFailure);
    }

    [AvaloniaFact]
    public async Task LocalProfileFalseSavingCallbackCannotRetireItsStillRunningOriginalFullTask()
    {
        var service = new BoundedProfiles(); using var profile = await BoundedProfileAsync(service);
        Task? nested = null; LocalProfileViewModel.ProfileSaveOperation? original = null; var fired = false;
        PropertyChangedEventHandler notice = (_, change) =>
        {
            if (fired || change.PropertyName != nameof(profile.IsSaving) || profile.IsSaving) return;
            fired = true; original = profile.LastSaveOperation!;
            Assert.False(original.ActualFullTask?.IsCompleted ?? false);
            profile.DisplayName = "Nested actual save";
            nested = profile.SaveCommand.ExecuteAsync(null);
            Assert.Null(original.RetirementReceipt); Assert.Equal(2, profile.FormRecovery.ChargedCustodyFrames);
        };
        profile.PropertyChanged += notice; profile.DisplayName = "First actual save";
        var full = profile.SaveCommand.ExecuteAsync(null);
        try
        {
            await full; Assert.NotNull(nested); await nested!;
            Assert.True(fired); Assert.Equal(2, service.Saves); Assert.Null(original!.RetirementReceipt);
        }
        finally
        {
            profile.PropertyChanged -= notice;
            await full; if (nested is not null) await nested;
        }
        profile.DisplayName = "After both real postludes"; await profile.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(original!.RetirementReceipt); Assert.Equal(1, profile.FormRecovery.ChargedCustodyFrames);
        Assert.Equal(3, service.Saves);
    }

    [AvaloniaFact]
    public async Task LocalProfileActualDiscardBorrowKeepsDisplacedSaveUntilLaterOriginalEntry()
    {
        var service = new BoundedProfiles(); using var profile = await BoundedProfileAsync(service);
        profile.DisplayName = "First saved baseline"; await profile.SaveCommand.ExecuteAsync(null);
        var original = profile.LastSaveOperation!; Task? nested = null; var fired = false;
        PropertyChangingEventHandler notice = (_, change) =>
        {
            if (fired || change.PropertyName != nameof(profile.DisplayName)) return;
            fired = true; nested = profile.SaveCommand.ExecuteAsync(null);
            Assert.Null(original.RetirementReceipt); Assert.Equal(2, profile.FormRecovery.ChargedCustodyFrames);
        };
        profile.DisplayName = "Unsaved at actual discard"; profile.PropertyChanging += notice;
        try { profile.DiscardCommand.Execute(null); Assert.True(fired); Assert.NotNull(nested); await nested!; }
        finally { profile.PropertyChanging -= notice; if (nested is not null) await nested; }
        Assert.Null(original.RetirementReceipt); Assert.Equal(2, service.Saves);
        profile.DisplayName = "Later original entry"; await profile.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(original.RetirementReceipt); Assert.Equal(1, profile.FormRecovery.ChargedCustodyFrames);
        Assert.Equal(3, service.Saves);
    }

    [AvaloniaTheory]
    [InlineData(false, "save")]
    [InlineData(false, "validation")]
    [InlineData(true, "save")]
    [InlineData(true, "validation")]
    public async Task LocalProfileDiscardBorrowSurvivesFeedbackCurrentnessLossAndNestedScopes(bool nestedDiscard, string feedback)
    {
        var service = new BoundedProfiles(); using var profile = await BoundedProfileAsync(service);
        profile.DisplayName = "Acknowledged original"; await profile.SaveCommand.ExecuteAsync(null);
        var original = profile.LastSaveOperation!; Task? nestedSave = null; var phase = 0;
        PropertyChangingEventHandler notice = (_, change) =>
        {
            if (change.PropertyName != nameof(profile.DisplayName) || phase == 2) return;
            if (nestedDiscard && phase == 0)
            {
                phase = 1;
                profile.DiscardCommand.Execute(null); // The outer original still owns its local Save borrow.
                Assert.Null(original.RetirementReceipt);
                return;
            }
            phase = 2;
            if (feedback == "save") profile.SaveMessage = "Changed during original discard";
            else profile.ValidationTarget = "Changed during original discard";
            // Both actual partial Changed hooks retire _discardIdentity, but neither ends this call.
            nestedSave = profile.SaveCommand.ExecuteAsync(null);
            Assert.Null(original.RetirementReceipt); Assert.False(original.Frame.IsExplicitlyRetired);
            Assert.Same(original.ActualReturnedValue, original.Frame.ActualReturnedValue);
            Assert.Equal(2, profile.FormRecovery.ChargedCustodyFrames);
        };
        profile.DisplayName = "Raw being discarded"; profile.PropertyChanging += notice;
        try { profile.DiscardCommand.Execute(null); Assert.Equal(2, phase); Assert.NotNull(nestedSave); await nestedSave!; }
        finally { profile.PropertyChanging -= notice; if (nestedSave is not null) await nestedSave; }
        Assert.Null(original.RetirementReceipt); Assert.Equal(2, service.Saves);
        profile.DisplayName = "After every actual discard returned"; await profile.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(original.RetirementReceipt); Assert.Equal(1, profile.FormRecovery.ChargedCustodyFrames);
        Assert.Equal(3, service.Saves);
    }

    [AvaloniaTheory]
    [InlineData("raw")]
    [InlineData("raw-aba")]
    [InlineData("feedback")]
    [InlineData("feedback-aba")]
    [InlineData("validation")]
    [InlineData("discard")]
    public async Task LocalProfileFullQuotaNoticeCannotOverwriteNewerOriginalCallbackInputOrFeedback(string callback)
    {
        var service = new BoundedProfiles { FailureAt = _ => new InvalidOperationException("Unresolved original save") };
        using var profile = await BoundedProfileAsync(service);
        for (var index = 0; index < 16; index++)
        { profile.DisplayName = "Unknown original " + index; await profile.SaveCommand.ExecuteAsync(null); }
        var original = profile.LastSaveOperation!; var originalMessage = profile.SaveMessage;
        var fired = false; var newerMessage = originalMessage; var newerName = profile.DisplayName;
        PropertyChangingEventHandler notice = (_, change) =>
        {
            if (fired || change.PropertyName != nameof(profile.SaveMessage)) return;
            fired = true;
            switch (callback)
            {
                case "raw": profile.DisplayName = "Newer raw callback value"; break;
                case "raw-aba": var oldName = profile.DisplayName; profile.DisplayName = "Intermediate raw"; profile.DisplayName = oldName; break;
                case "feedback": profile.SaveMessage = "Newer feedback"; break;
                case "feedback-aba": profile.SaveMessage = "Intermediate feedback"; profile.SaveMessage = originalMessage; break;
                case "validation": profile.ValidationTarget = "Newer validation target"; break;
                case "discard": profile.DiscardCommand.Execute(null); break;
            }
            newerMessage = profile.SaveMessage; newerName = profile.DisplayName;
        };
        profile.PropertyChanging += notice;
        try { await profile.SaveCommand.ExecuteAsync(null); }
        finally { profile.PropertyChanging -= notice; }
        Assert.True(fired); Assert.Equal(newerName, profile.DisplayName); Assert.Equal(newerMessage, profile.SaveMessage);
        Assert.NotEqual(Aquavelle.UI.Localization.AppText.Get("ui.local.profile.save.custody.full"), profile.SaveMessage);
        if (callback == "validation") Assert.Equal("Newer validation target", profile.ValidationTarget);
        if (callback == "discard") { Assert.False(profile.IsDirty); Assert.Equal(profile.SavedDisplayName, profile.DisplayName); }
        Assert.Same(original, profile.LastSaveOperation); Assert.Null(original.RetirementReceipt);
        Assert.Equal(16, service.Saves); Assert.Equal(16, profile.FormRecovery.ChargedCustodyFrames);
    }

    [AvaloniaFact]
    public async Task LocalProfileRawReaderReturnsBeforeSavingPublicationAndActualServiceEntry()
    {
        var service = new BoundedProfiles(); using var profile = await BoundedProfileAsync(service);
        var stable = profile.FormRecovery; var publications = 0; var serviceEntries = 0;
        void AssertOriginalReader()
        {
            var work = profile.LastSaveOperation!;
            Assert.Same(stable, work.OriginalRecovery); Assert.True(work.InputReadReturned);
            Assert.Null(work.InputReadBorrow); Assert.Null(work.InputReadFailure);
            Assert.Equal("  Exact raw values  ", work.SubmittedValues!.DisplayName);
            Assert.Equal(Currency.EUR, work.SubmittedValues.PreferredCurrency);
            Assert.Throws<InvalidOperationException>(() => stable.Current);
            Assert.Throws<InvalidOperationException>(() => work.Frame.Captured);
        }
        service.BeforeSave = () => { serviceEntries++; AssertOriginalReader(); };
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (args.PropertyName != nameof(profile.IsSaving) || !profile.IsSaving) return;
            publications++; AssertOriginalReader();
        };
        profile.DisplayName = "  Exact raw values  "; profile.PreferredCurrency = Currency.EUR;
        profile.PropertyChanged += changed;
        try { await profile.SaveCommand.ExecuteAsync(null); }
        finally { profile.PropertyChanged -= changed; }
        Assert.Equal(1, publications); Assert.Equal(1, serviceEntries); Assert.Equal(1, service.Saves);
        Assert.Equal("Exact raw values", profile.DisplayName); Assert.False(profile.IsDirty);
        Assert.Null(profile.LastSaveOperation!.FirstFailure); Assert.Null(profile.FormBookkeepingFailure);
    }

    [AvaloniaFact]
    public async Task LocalProfileDiscardRejectsSameRawBookkeepingStampChangeDuringOriginalCallback()
    {
        var service = new BoundedProfiles(); using var profile = await BoundedProfileAsync(service);
        profile.DisplayName = "Saved actual baseline"; await profile.SaveCommand.ExecuteAsync(null);
        var original = profile.LastSaveOperation!; profile.DisplayName = "Draft before discard";
        var before = ProfileInputStamp(profile); var failure = new IOException("Original callback bookkeeping fact");
        var fired = false;
        PropertyChangingEventHandler changed = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(profile.DisplayName)) return;
            fired = true;
            profile.FormRecovery.RecordActionFailure(original.Frame, profile, failure);
            var after = ProfileInputStamp(profile);
            Assert.NotSame(before, after); Assert.Equal(before.InputVersion, after.InputVersion);
        };
        profile.PropertyChanging += changed;
        try { profile.DiscardCommand.Execute(null); }
        finally { profile.PropertyChanging -= changed; }
        Assert.True(fired); Assert.Equal("Draft before discard", profile.DisplayName); Assert.True(profile.IsDirty);
        Assert.Equal("Saved actual baseline", profile.SavedDisplayName); Assert.Equal(1, service.Saves);
        Assert.Same(failure, original.Frame.FirstFailure); Assert.Null(original.RetirementReceipt);
    }

    private static async Task<LocalProfileViewModel> BoundedProfileAsync(ILocalProfileService service)
    {
        var profile = new LocalProfileViewModel(new ShellLifetimeAppInfo(), new FormInitialization(), service,
            new ShellLifetimeAccessibility(), NullLogger<LocalProfileViewModel>.Instance);
        await profile.InitializeCommand.ExecuteAsync(null); return profile;
    }
    private sealed class BoundedProfiles : ILocalProfileService
    {
        private AppProfileDto _saved = new(Guid.NewGuid(), "Initial local name", Currency.INR, DateTime.UtcNow);
        internal Func<int, Exception?>? FailureAt { get; init; }
        internal int Saves { get; private set; }
        internal Action? BeforeSave { get; set; }
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_saved);
        public Task<AppProfileDto> SaveAsync(string name, Currency currency, CancellationToken ct = default)
        {
            Saves++; BeforeSave?.Invoke(); var failure = FailureAt?.Invoke(Saves);
            if (failure is not null) return Task.FromException<AppProfileDto>(failure);
            _saved = _saved with { DisplayName = name.Trim(), PreferredCurrency = currency };
            return Task.FromResult(_saved);
        }
    }
}
