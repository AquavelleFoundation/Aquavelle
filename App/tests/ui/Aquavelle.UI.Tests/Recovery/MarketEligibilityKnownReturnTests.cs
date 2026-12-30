// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Collections.Specialized;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Original managed commands and existing Gateway ports. All authored UNRUN/uncompiled.
// Honest synthetic reply data establishes no actual Server policy, eligibility or native memory result.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MarketThirtyTwoHonestQueriesInstallEachActualSnapshotAndOnlyLaterExplicitReloadRetiresOlderReturns(bool emptyPolicy)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var basis = market.Listing!; var calls = 0; var notifications = 0; DiscoveryViewModel.MarketEligibilityRead? first = null; ListingEligibilityDto? previous = null;
        http.Route = (request, _) => { Assert.True(MarketEligibilityRequest(request)); calls++; return R1137EligibilityReply(basis, emptyPolicy); };
        PropertyChangedEventHandler observed = (_, args) => { if (args.PropertyName == nameof(market.Eligibility)) notifications++; };
        market.PropertyChanged += observed;
        try
        {
            for (var index = 0; index < 32; index++)
            {
                var command = market.LoadEligibilityCommand.ExecuteAsync(null); await command; var work = market.MarketEligibilityReads.Last(); first ??= work;
                var returned = await work.QueryTask!;
                Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
                Assert.Same(returned, market.Eligibility); Assert.Same(returned, work.ReturnedValue); Assert.Same(returned, work.InstalledResultAcknowledgement);
                Assert.NotSame(previous, returned); previous = returned; Assert.NotNull(work.CleanQueryReturns); Assert.NotNull(work.ValidatedResultJson);
                Assert.NotNull(work.InstalledProofBaseline); Assert.False(work.ResponseRejected); Assert.Null(work.FirstFailure); Assert.False(market.HasDraft);
                Assert.Equal(Math.Min(index + 1, 2), market.MarketEligibilityReads.Count); Assert.Equal(Math.Min(index + 1, 2), market.MarketRetentionScope.ChargedCustodyFrames);
            }
        }
        finally { market.PropertyChanged -= observed; }
        Assert.Equal(32, calls); Assert.Equal(32, notifications); Assert.True(first!.Action.IsExplicitlyRetired);
        Assert.False(review.IsOpen); // Actual query data opens no publication review or approval by itself.
    }

    [AvaloniaTheory]
    [InlineData("id")] [InlineData("empty-id")] [InlineData("revision")] [InlineData("zero-revision")]
    [InlineData("21-proof")] [InlineData("128-proof")] [InlineData("null-proof")] [InlineData("null-row")]
    [InlineData("empty-evidence-id")] [InlineData("empty-media-id")] [InlineData("null-reason")]
    [InlineData("21-kinds")] [InlineData("11-sources")]
    public async Task MarketMalformedEligibilityNeverBecomesInstalledProofOrAcknowledgedQuery(string mismatch)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var basis = market.Listing!; var result = R1137Eligibility(basis);
        result = mismatch switch
        {
            "id" => result with { ListingId = Guid.NewGuid() }, "empty-id" => result with { ListingId = Guid.Empty },
            "revision" => result with { ListingRevision = result.ListingRevision + 1 }, "zero-revision" => result with { ListingRevision = 0 },
            "21-proof" => result with { Evidence = R1137Proof(21) }, "128-proof" => result with { Evidence = R1137Proof(128) },
            "null-proof" => result with { Evidence = null! }, "null-row" => result with { Evidence = [null!] },
            "empty-evidence-id" => result with { Evidence = [result.Evidence[0] with { Id = Guid.Empty }] },
            "empty-media-id" => result with { Evidence = [result.Evidence[0] with { MediaId = Guid.Empty }] },
            "null-reason" => result with { Reason = null! }, "21-kinds" => result with { RequiredEvidenceKinds = Enumerable.Repeat("owner-proof", 21).ToArray() },
            _ => result with { PolicySources = Enumerable.Repeat(R1137Source(), 11).ToArray() }
        };
        var before = market.CaptureDraft().ToJsonString(); http.Route = (request, _) => Task.FromResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto));
        await market.LoadEligibilityCommand.ExecuteAsync(null); var work = Assert.Single(market.MarketEligibilityReads);
        Assert.True(work.ReturnObserved); Assert.True(work.ResponseRejected); Assert.Null(work.InstalledResultAcknowledgement);
        Assert.Null(work.InstalledProofBaseline); Assert.Equal(before, market.CaptureDraft().ToJsonString());
        Assert.Null(market.Eligibility); Assert.Empty(market.ListingProof); Assert.NotNull(work.FirstFailure); Assert.False(work.Action.IsExplicitlyRetired);
        Assert.Equal(128, Aquavelle.UI.Recovery.MarketListingRawForm.MaximumProofFacts); // Response cap20 does not shrink raw preservation.
    }

    [AvaloniaFact]
    public async Task MarketTwentyReceivedProofRowsKeepLiteralExpiredEqualTimestampAndDuplicatePolicyMetadata()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var source = R1137Source() with { Title = "  Source e\u0301  ", License = "  supplied licence  " };
        var result = R1137Eligibility(market.Listing!) with { Reason = "  original policy e\u0301  ", RequiredEvidenceKinds = ["owner-proof", "owner-proof"], PolicySources = [source, source], Evidence = R1137Proof(20) };
        http.Route = (_, _) => Task.FromResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto));
        await market.LoadEligibilityCommand.ExecuteAsync(null); var work = Assert.Single(market.MarketEligibilityReads); var returned = await work.QueryTask!;
        Assert.Same(returned, work.InstalledResultAcknowledgement); Assert.Equal(20, market.ListingProof.Count);
        Assert.Equal(result.Reason, market.Status); Assert.Equal(result.RequiredEvidenceKinds, market.ProofKinds);
        Assert.Equal(source.Title, returned.PolicySources[0].Title); Assert.Equal(2, returned.PolicySources.Length);
        Assert.All(market.ListingProof, proof => { Assert.Equal(DateTimeOffset.UnixEpoch, proof.ObservedAtUtc); Assert.Equal(proof.ObservedAtUtc, proof.ExpiresAtUtc); });
        Assert.False(review.IsOpen); // Expired/equal timestamps are received data, not proof approval or freshness.
    }

    [AvaloniaTheory]
    [InlineData("dto")] [InlineData("kinds")] [InlineData("evidence-array")]
    [InlineData("evidence-row")] [InlineData("sources-array")] [InlineData("source-row")]
    public async Task MarketQueryCurrentDtoAndNestedArrayAliasesDenyTheOriginalUntilAnActualLaterRelease(string alias)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session); var basis = market.Listing!;
        http.Route = (_, _) => R1137EligibilityReply(basis); var first = await R1137TwoQueries(market); var old = first.ReturnedValue!; var current = market.Eligibility!;
        market.Eligibility = alias switch
        {
            "dto" => old, "kinds" => current with { Reason = "current alias", RequiredEvidenceKinds = old.RequiredEvidenceKinds },
            "evidence-array" => current with { Evidence = old.Evidence }, "evidence-row" => current with { Evidence = [old.Evidence[0]] },
            "sources-array" => current with { PolicySources = old.PolicySources }, _ => current with { PolicySources = [old.PolicySources[0]] }
        };
        await market.LoadEligibilityCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
        Assert.NotSame(old, market.Eligibility);
        await market.LoadEligibilityCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MarketMutatedOldResultCannotUseItsEarlierInstalledReceiptToRetireDifferentPolicyData(bool sourceRow)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session); var basis = market.Listing!;
        http.Route = (_, _) => R1137EligibilityReply(basis); await market.LoadEligibilityCommand.ExecuteAsync(null); var first = Assert.Single(market.MarketEligibilityReads); var old = first.ReturnedValue!;
        Assert.Same(old, first.InstalledResultAcknowledgement);
        if (sourceRow) old.PolicySources[0] = old.PolicySources[0] with { Title = "Externally replaced array cell" }; else old.RequiredEvidenceKinds[0] = "externally-replaced-kind";
        await market.LoadEligibilityCommand.ExecuteAsync(null); await market.LoadEligibilityCommand.ExecuteAsync(null);
        Assert.Contains(first, market.MarketEligibilityReads); Assert.False(first.Action.IsExplicitlyRetired); Assert.Null(first.FirstFailure);
        Assert.NotSame(old, market.Eligibility); Assert.Equal(3, market.MarketRetentionScope.ChargedCustodyFrames);
    }

    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task MarketActualIncomingAndPreviousEligibilitySetterValuesStayBorrowedThroughFinalCallbacks(bool outgoing, bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        http.Route = (_, _) => R1137EligibilityReply(market.Listing!); var first = await R1137TwoQueries(market); if (outgoing) market.Eligibility = first.ReturnedValue;
        var called = false; Task? nested = null;
        void Borrowed(string? property)
        {
            if (called || property != nameof(market.Eligibility)) return; called = true;
            market.ClearPrivateContext(); PrepareMarketEligibilityEditor(market, session);
            nested = market.LoadEligibilityCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
        }
        PropertyChangingEventHandler changing = (_, args) => Borrowed(args.PropertyName); PropertyChangedEventHandler didChange = (_, args) => Borrowed(args.PropertyName);
        if (changed) market.PropertyChanged += didChange; else market.PropertyChanging += changing;
        try { market.Eligibility = outgoing ? null : first.ReturnedValue; }
        finally { if (changed) market.PropertyChanged -= didChange; else market.PropertyChanging -= changing; }
        Assert.True(called); Assert.NotNull(nested); await nested!; Assert.False(first.Action.IsExplicitlyRetired);
        await market.LoadEligibilityCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData("eligibility-changing")] [InlineData("eligibility-changed")] [InlineData("proof-clear")] [InlineData("proof-add")]
    public async Task MarketActualQueryPublicationOrProofMergeReentryNeverAcknowledgesThePartialInstalledTuple(string point)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        http.Route = (_, _) => R1137EligibilityReply(market.Listing!); var called = false;
        void Reenter() { if (called) return; called = true; market.Name = "Newer callback raw"; }
        PropertyChangingEventHandler changing = (_, args) => { if (point == "eligibility-changing" && args.PropertyName == nameof(market.Eligibility)) Reenter(); };
        PropertyChangedEventHandler changed = (_, args) => { if (point == "eligibility-changed" && args.PropertyName == nameof(market.Eligibility)) Reenter(); };
        NotifyCollectionChangedEventHandler proof = (_, args) => { if (point == "proof-clear" && args.Action == NotifyCollectionChangedAction.Reset || point == "proof-add" && args.Action == NotifyCollectionChangedAction.Add) Reenter(); };
        market.PropertyChanging += changing; market.PropertyChanged += changed; market.ListingProof.CollectionChanged += proof;
        try { await market.LoadEligibilityCommand.ExecuteAsync(null); }
        finally { market.PropertyChanging -= changing; market.PropertyChanged -= changed; market.ListingProof.CollectionChanged -= proof; }
        var work = Assert.Single(market.MarketEligibilityReads); Assert.True(called); Assert.True(work.ReturnObserved);
        Assert.Null(work.InstalledResultAcknowledgement); Assert.Null(work.InstalledProofBaseline); Assert.False(work.Action.IsExplicitlyRetired);
        Assert.Equal("Newer callback raw", market.Name); Assert.Null(market.CaptureDraft()["proofRevision"]);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MarketQueryRetirementWaitsForTheActualOwnerReadAcrossItsBusyEdges(bool release)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        http.Route = (_, _) => R1137EligibilityReply(market.Listing!); var first = await R1137TwoQueries(market);
        var called = false; Task? nested = null;
        void Borrowed(string? property)
        {
            if (called || property != nameof(market.IsBusy) || market.IsBusy) return; called = true;
            Assert.True(market.HasRequestBorrow); market.ClearPrivateContext(); PrepareMarketEligibilityEditor(market, session);
            nested = market.LoadEligibilityCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
        }
        PropertyChangingEventHandler changing = (_, args) => Borrowed(args.PropertyName); PropertyChangedEventHandler changed = (_, args) => Borrowed(args.PropertyName);
        if (release) market.PropertyChanged += changed; else market.PropertyChanging += changing;
        try { await market.RefreshProofCommand.ExecuteAsync(null); } // The actual owner read still enters and releases Busy even with no selected proof.
        finally { if (release) market.PropertyChanged -= changed; else market.PropertyChanging -= changing; }
        Assert.True(called); Assert.NotNull(nested); await nested!; Assert.False(first.Action.IsExplicitlyRetired); Assert.False(market.HasRequestBorrow);
        await market.LoadEligibilityCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task MarketOriginalUnknownQueryStaysHeldAcrossLaterHonestResultsAndFreshEditors()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var original = new HttpRequestException("Actual original query outcome was not received");
        http.Route = (_, _) => Task.FromException<HttpResponseMessage>(original); await market.LoadEligibilityCommand.ExecuteAsync(null); var unknown = Assert.Single(market.MarketEligibilityReads);
        for (var index = 0; index < 20; index++)
        {
            market.ClearPrivateContext(); PrepareMarketEligibilityEditor(market, session); var basis = market.Listing!; http.Route = (_, _) => R1137EligibilityReply(basis);
            await market.LoadEligibilityCommand.ExecuteAsync(null); Assert.Contains(unknown, market.MarketEligibilityReads); Assert.False(unknown.Action.IsExplicitlyRetired);
            Assert.Same(original, unknown.FirstFailure); Assert.Same(original, unknown.OriginalQueryFailure); Assert.Same(session.Client, unknown.FirstFailureReceiver);
            Assert.Null(unknown.InstalledResultAcknowledgement); Assert.Equal(index == 0 ? 2 : 3, market.MarketRetentionScope.ChargedCustodyFrames);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MarketPendingExactQueryAndFullCommandRemainUnfinishedUntilTheActualLateOrCancelledReturn(bool stop)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session); var basis = market.Listing!;
        var started = PresentationSignal(); var response = MarketResponse(); Task? settled = null;
        http.Route = (_, _) => { started.TrySetResult(); return response.Task; };
        var actual = market.LoadEligibilityCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); var work = Assert.Single(market.MarketEligibilityReads);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.QueryTask is not null, actual);
            Assert.Same(actual, work.CommandTask); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.False(work.QueryTask!.IsCompleted); Assert.False(actual.IsCompleted); Assert.Null(work.QueryBindingFailure);
            if (stop) { var cleanup = new PresentationCleanup(); settled = market.BeginStop(cleanup); cleanup.ThrowIfFailed(); Assert.False(settled.IsCompleted); }
            else market.ClearPrivateContext();
            if (stop) Assert.True(work.Recovery.TryGetOwnedInputStamp(out _)); // Sealing alone does not cut editable roots.
            else { Assert.False(work.Recovery.TryGetOwnedInputStamp(out var gone)); Assert.Null(gone); Assert.Throws<InvalidOperationException>(() => work.Recovery.Current); }
            AssertMarketCapturedValues(market, work.CapturePrefix);
            Assert.Equal(1, market.MarketRetentionScope.ChargedCustodyFrames); Assert.Null(market.MarketClosedSnapshotFailure);
            Assert.False(actual.IsCompleted); Assert.False(work.Action.IsExplicitlyRetired);
        }
        finally { response.TrySetResult(PresentationJson(R1137Eligibility(basis), PlatformJsonContext.Default.ListingEligibilityDto)); await actual; if (settled is not null) await settled; }
        var completed = Assert.Single(market.MarketEligibilityReads); Assert.Null(completed.InstalledResultAcknowledgement); Assert.Null(completed.InstalledProofBaseline);
        Assert.False(completed.Action.IsExplicitlyRetired); Assert.Null(market.Eligibility);
        if (stop) { Assert.NotNull(completed.OriginalQueryFailure); Assert.False(completed.ReturnObserved); }
        else { Assert.True(completed.ReturnObserved); Assert.Same(await completed.QueryTask!, completed.ReturnedValue);
            Assert.False(completed.Recovery.TryGetOwnedInputStamp(out _)); Assert.Null(completed.BookkeepingFailure); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MarketActualProofAddAndRemoveCallbacksKeepTheirWholeOriginalQueryBorrowScope(bool remove)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        http.Route = (_, _) => R1137EligibilityReply(market.Listing!); var first = await R1137TwoQueries(market);
        if (remove) market.SelectedProof = Assert.Single(market.ListingProof);
        else
        {
            // Synthetic App proof-editor state only; this establishes no real media-asset permission.
            market.UploadedProof = new MediaDto { Id = Guid.NewGuid(), Status = "ready" };
            market.ProofKind = "owner-proof"; market.ProofDescription = "Original proof editor values";
            market.ProofObservedUtc = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        }
        var fired = false; Task? nested = null;
        NotifyCollectionChangedEventHandler callback = (_, args) =>
        {
            if (fired || args.Action != (remove ? NotifyCollectionChangedAction.Remove : NotifyCollectionChangedAction.Add)) return; fired = true;
            market.ClearPrivateContext(); PrepareMarketEligibilityEditor(market, session);
            nested = market.LoadEligibilityCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
        };
        market.ListingProof.CollectionChanged += callback;
        try { if (remove) market.RemoveListingProofCommand.Execute(null); else market.AddListingProofCommand.Execute(null); }
        finally { market.ListingProof.CollectionChanged -= callback; }
        Assert.True(fired); Assert.NotNull(nested); await nested!; Assert.False(first.Action.IsExplicitlyRetired);
        await market.LoadEligibilityCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task MarketRestoredEmptyQueryTargetCannotAcknowledgeAMatchingMalformedResponse()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var snapshot = market.CaptureDraft(); snapshot["editorId"] = Guid.Empty.ToString(); market.RestoreDraft(snapshot);
        var result = R1137Eligibility(market.Listing!) with { ListingId = Guid.Empty };
        http.Route = (request, _) => { Assert.Contains(Guid.Empty.ToString("D"), request.RequestUri!.AbsolutePath); return Task.FromResult(PresentationJson(result, PlatformJsonContext.Default.ListingEligibilityDto)); };
        await market.LoadEligibilityCommand.ExecuteAsync(null); var work = Assert.Single(market.MarketEligibilityReads);
        Assert.Equal(Guid.Empty, work.Values.EditingId); Assert.True(work.ReturnObserved); Assert.True(work.ResponseRejected);
        Assert.Null(work.InstalledResultAcknowledgement); Assert.Null(market.Eligibility); Assert.Empty(market.ListingProof);
    }

    [AvaloniaFact]
    public async Task MarketActualEligibilitySetterThrowRestoresItsParentBorrowAndPreservesTheOriginalException()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        http.Route = (_, _) => R1137EligibilityReply(market.Listing!); var first = await R1137TwoQueries(market);
        var original = new IOException("Actual Eligibility observer failure");
        PropertyChangingEventHandler observer = (_, args) => { if (args.PropertyName == nameof(market.Eligibility)) throw original; };
        market.PropertyChanging += observer;
        try { Assert.Same(original, Assert.Throws<IOException>(() => market.Eligibility = first.ReturnedValue)); }
        finally { market.PropertyChanging -= observer; }
        Assert.False(first.Action.IsExplicitlyRetired); await market.LoadEligibilityCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task MarketMutableArrayChangeInsideActualEligibilityPublicationCannotReceiveTheEarlierResultSnapshotAck()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        http.Route = (_, _) => R1137EligibilityReply(market.Listing!); var fired = false;
        PropertyChangedEventHandler observer = (_, args) =>
        { if (fired || args.PropertyName != nameof(market.Eligibility)) return; fired = true; market.Eligibility!.RequiredEvidenceKinds[0] = "callback-changed-array-cell"; };
        market.PropertyChanged += observer;
        try { await market.LoadEligibilityCommand.ExecuteAsync(null); }
        finally { market.PropertyChanged -= observer; }
        var work = Assert.Single(market.MarketEligibilityReads); Assert.True(fired); Assert.True(work.ReturnObserved);
        Assert.Null(work.InstalledResultAcknowledgement); Assert.NotNull(work.ValidatedResultJson); Assert.False(work.Action.IsExplicitlyRetired);
        await market.LoadEligibilityCommand.ExecuteAsync(null); await market.LoadEligibilityCommand.ExecuteAsync(null);
        Assert.Contains(work, market.MarketEligibilityReads); Assert.False(work.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MarketNewerEligibilitySetterA_B_AInvalidatesOriginalProofAndStatusContinuation(bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var basis = market.Listing!; http.Route = (_, _) => R1137EligibilityReply(basis); var fired = false;
        void Replace(string? property)
        {
            if (fired || property != nameof(market.Eligibility)) return; fired = true;
            var previous = market.Eligibility; market.Eligibility = R1137Eligibility(basis) with { Reason = "Newer explicit result" }; market.Eligibility = previous;
            market.Status = "Newer explicit feedback";
        }
        PropertyChangingEventHandler changing = (_, args) => Replace(args.PropertyName); PropertyChangedEventHandler didChange = (_, args) => Replace(args.PropertyName);
        if (changed) market.PropertyChanged += didChange; else market.PropertyChanging += changing;
        try { await market.LoadEligibilityCommand.ExecuteAsync(null); }
        finally { if (changed) market.PropertyChanged -= didChange; else market.PropertyChanging -= changing; }
        var work = Assert.Single(market.MarketEligibilityReads); Assert.True(fired); Assert.True(work.ReturnObserved);
        Assert.Null(work.InstalledResultAcknowledgement); Assert.Null(work.InstalledProofBaseline); Assert.Empty(market.ListingProof);
        Assert.Null(market.CaptureDraft()["proofRevision"]); Assert.Equal("Newer explicit feedback", market.Status);
        if (changed) Assert.Same(work.ReturnedValue, market.Eligibility); else Assert.Null(market.Eligibility);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MarketPendingQueryNewerEligibilityOutputKeepsItsFeedbackAfterTheGenuineOldReturn(bool restorePrevious)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session); var basis = market.Listing!;
        var started = PresentationSignal(); var response = MarketResponse(); http.Route = (_, _) => { started.TrySetResult(); return response.Task; };
        var actual = market.LoadEligibilityCommand.ExecuteAsync(null); ListingEligibilityDto? expected = null;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); var previous = market.Eligibility;
            market.Eligibility = R1137Eligibility(basis) with { Reason = "Newer owned output" };
            if (restorePrevious) market.Eligibility = previous;
            expected = market.Eligibility; market.Status = "Newer feedback while original query was pending";
        }
        finally { response.TrySetResult(PresentationJson(R1137Eligibility(basis), PlatformJsonContext.Default.ListingEligibilityDto)); await actual; }
        var work = Assert.Single(market.MarketEligibilityReads); Assert.True(work.ReturnObserved); Assert.Same(expected, market.Eligibility);
        Assert.Equal("Newer feedback while original query was pending", market.Status); Assert.Empty(market.ListingProof);
        Assert.Null(work.InstalledResultAcknowledgement); Assert.Null(work.InstalledProofBaseline); Assert.Null(work.FirstFailure);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MarketActualEligibilityObserverNewerOutputAndThrowRetainTheErrorWithoutOverwritingNewerFeedback(bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session); var basis = market.Listing!;
        http.Route = (_, _) => R1137EligibilityReply(basis); var fired = false; var original = new IOException("Actual eligibility observer fault after newer output");
        var newer = R1137Eligibility(basis) with { Reason = "Newer actual setter output" };
        void Replace(string? property)
        {
            if (fired || property != nameof(market.Eligibility)) return; fired = true;
            market.Eligibility = newer; market.Status = "Newer feedback before actual observer fault"; throw original;
        }
        PropertyChangingEventHandler changing = (_, args) => Replace(args.PropertyName); PropertyChangedEventHandler didChange = (_, args) => Replace(args.PropertyName);
        if (changed) market.PropertyChanged += didChange; else market.PropertyChanging += changing;
        try { await market.LoadEligibilityCommand.ExecuteAsync(null); }
        finally { if (changed) market.PropertyChanged -= didChange; else market.PropertyChanging -= changing; }
        var work = Assert.Single(market.MarketEligibilityReads); Assert.True(fired); Assert.True(work.ReturnObserved);
        Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure); Assert.Same(newer, market.Eligibility);
        Assert.Equal("Newer feedback before actual observer fault", market.Status); Assert.Empty(market.ListingProof);
        Assert.Null(work.InstalledResultAcknowledgement); Assert.Null(work.InstalledProofBaseline); Assert.False(work.Action.IsExplicitlyRetired);
    }

    private static async Task<DiscoveryViewModel.MarketEligibilityRead> R1137TwoQueries(DiscoveryViewModel market)
    {
        await market.LoadEligibilityCommand.ExecuteAsync(null); var first = Assert.Single(market.MarketEligibilityReads);
        await market.LoadEligibilityCommand.ExecuteAsync(null); Assert.Equal(2, market.MarketEligibilityReads.Count);
        Assert.False(first.Action.IsExplicitlyRetired); Assert.Same(first.ReturnedValue, first.InstalledResultAcknowledgement); return first;
    }
    private static ListingEvidenceDto[] R1137Proof(int count) => Enumerable.Range(0, count).Select(index => new ListingEvidenceDto(
        Guid.NewGuid(), "owner-proof", Guid.NewGuid(), "Original proof " + index, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)).ToArray();
    private static SourceDto R1137Source() => new() { Title = "Operator reference", Url = "https://example.invalid/reference", License = "Synthetic reference rights", Version = "v1" };
    private static ListingEligibilityDto R1137Eligibility(ListingDto basis, bool emptyPolicy = false) => emptyPolicy
        ? new(basis.Id, basis.Revision, "review-required", "No unique current operator policy covers this listing.", null, null, [], [], [])
        : new(basis.Id, basis.Revision, "pending-review", "Configured reference policy restriction.", "reference-policy", "v1", ["owner-proof"], R1137Proof(1), [R1137Source()]);
    private static Task<HttpResponseMessage> R1137EligibilityReply(ListingDto basis, bool emptyPolicy = false) =>
        Task.FromResult(PresentationJson(R1137Eligibility(basis, emptyPolicy), PlatformJsonContext.Default.ListingEligibilityDto));
}
