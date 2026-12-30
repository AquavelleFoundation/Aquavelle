// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Globalization;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Localization;

namespace Aquavelle.UI.Tests.Features.Connected;

// Exercise the real public Add command and isolated session/editor harness. Source cases are UNRUN.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData("00:00 +00:00")]
    [InlineData("12:34:56Z")]
    [InlineData("2000-02-29Z")]
    [InlineData("2000-02Z")]
    [InlineData("2000-02-29T12:34Z")]
    [InlineData("2000-02-29T12Z")]
    [InlineData("02/03/2000 12:34:56+00:00")]
    [InlineData("2000-2-29T12:34:56Z")]
    [InlineData("2000-02-29 12:34:56Z")]
    [InlineData("2000-02-29t12:34:56Z")]
    [InlineData("2000-02-29T12:34:56z")]
    [InlineData("2000-02-29T12:34:56")]
    [InlineData("2000-02-29T12:34:56+01:00")]
    [InlineData("2000-02-29T12:34:56-00:00")]
    [InlineData("2000-02-29T12:34:56+0000")]
    [InlineData("2000-02-29T12:34:56+00")]
    [InlineData("2000-02-29T12:34:56.Z")]
    [InlineData("2000-02-29T12:34:56.12345678Z")]
    [InlineData("2000-02-29T12:34:56,1Z")]
    [InlineData("2000-02-29T12:34:56.1e2Z")]
    [InlineData("2000-02-29T12:34:56.١Z")]
    [InlineData("２０００-02-29T12:34:56Z")]
    [InlineData("2000-٠٢-29T12:34:56Z")]
    [InlineData("2000-02-30T12:34:56Z")]
    [InlineData("1900-02-29T12:34:56Z")]
    [InlineData("2001-02-29T12:34:56Z")]
    [InlineData("0000-01-01T12:34:56Z")]
    [InlineData("2000-13-01T12:34:56Z")]
    [InlineData("2000-02-29T24:00:00Z")]
    [InlineData("2000-02-29T12:60:00Z")]
    [InlineData("2000-02-29T12:34:60Z")]
    [InlineData(" 2000-02-29T12:34:56Z")]
    [InlineData("2000-02-29T12:34:56Z ")]
    [InlineData("2000-02-29T12:34:56Z\n")]
    public async Task IncompleteOrMalformedProofTimestampsPreserveBothActualDraftFields(string invalid)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        PrepareTimestampProof(market);
        var requests = 0; http.Route = (_, _) => { requests++; throw new InvalidOperationException("Add must not send a request."); };

        market.ProofObservedUtc = invalid; market.ProofExpiresUtc = "";
        AssertTimestampAddRefusesWithoutChangingDraft(market, "ui.market.proof.utc.required");
        market.ProofObservedUtc = "2000-02-29T12:34:56Z"; market.ProofExpiresUtc = invalid;
        AssertTimestampAddRefusesWithoutChangingDraft(market, "ui.market.proof.utc.required");

        Assert.Equal(0, requests); Assert.Empty(market.MarketSubmissions);
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public async Task MissingObservedTimestampIsNeverFilledFromTheCurrentDate(string? observed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        PrepareTimestampProof(market); market.ProofObservedUtc = observed!;

        AssertTimestampAddRefusesWithoutChangingDraft(market, "ui.market.proof.utc.required");
    }

    [AvaloniaTheory]
    [InlineData("", 0L, "Z")]
    [InlineData(".1", 1000000L, "Z")]
    [InlineData(".12", 1200000L, "Z")]
    [InlineData(".123", 1230000L, "Z")]
    [InlineData(".1234", 1234000L, "Z")]
    [InlineData(".12345", 1234500L, "Z")]
    [InlineData(".123456", 1234560L, "Z")]
    [InlineData(".1234567", 1234567L, "Z")]
    [InlineData(".1200000", 1200000L, "Z")]
    [InlineData("", 0L, "+00:00")]
    [InlineData(".1", 1000000L, "+00:00")]
    [InlineData(".12", 1200000L, "+00:00")]
    [InlineData(".123", 1230000L, "+00:00")]
    [InlineData(".1234", 1234000L, "+00:00")]
    [InlineData(".12345", 1234500L, "+00:00")]
    [InlineData(".123456", 1234560L, "+00:00")]
    [InlineData(".1234567", 1234567L, "+00:00")]
    [InlineData(".1200000", 1200000L, "+00:00")]
    public async Task CompleteUtcLeapDateAndFractionPrecisionAppendExactlyOneProof(
        string fraction, long fractionalTicks, string suffix)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var media = PrepareTimestampProof(market); var original = Assert.Single(market.ListingProof);
        var eligibility = market.Eligibility; var description = market.ProofDescription;
        market.ProofObservedUtc = "2000-02-29T12:34:56" + fraction + suffix;
        market.ProofExpiresUtc = "2000-03-01T12:34:56" + fraction + suffix;

        market.AddListingProofCommand.Execute(null);

        Assert.Equal(2, market.ListingProof.Count); Assert.Same(original, market.ListingProof[0]);
        var added = market.ListingProof[1]; Assert.Equal(media.Id, added.MediaId);
        Assert.Equal("operator-required-kind", added.Kind); Assert.Equal(description, added.Description);
        Assert.Equal(new DateTimeOffset(2000, 2, 29, 12, 34, 56, TimeSpan.Zero).AddTicks(fractionalTicks), added.ObservedAtUtc);
        Assert.Equal(new DateTimeOffset(2000, 3, 1, 12, 34, 56, TimeSpan.Zero).AddTicks(fractionalTicks), added.ExpiresAtUtc);
        Assert.Equal(TimeSpan.Zero, added.ObservedAtUtc.Offset); Assert.Equal(TimeSpan.Zero, added.ExpiresAtUtc!.Value.Offset);
        Assert.Same(eligibility, market.Eligibility); AssertTimestampEditorClearedAfterAdd(market);
    }

    [AvaloniaTheory]
    [InlineData("en-US")]
    [InlineData("fr-FR")]
    [InlineData("th-TH")]
    [InlineData("ar-SA")]
    public async Task ProofDatesUseTheSuppliedGregorianDateAcrossAmbientCultures(string culture)
    {
        var ambient = CultureInfo.CurrentCulture; var ambientUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
            using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
            using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
            PrepareTimestampProof(market); market.ProofObservedUtc = "29/02/2000 12:34:56+00:00";
            AssertTimestampAddRefusesWithoutChangingDraft(market, "ui.market.proof.utc.required");

            market.ProofObservedUtc = "2000-02-29T12:34:56.0000001+00:00";
            market.AddListingProofCommand.Execute(null);

            Assert.Equal(2, market.ListingProof.Count);
            Assert.Equal(new DateTimeOffset(2000, 2, 29, 12, 34, 56, TimeSpan.Zero).AddTicks(1), market.ListingProof[1].ObservedAtUtc);
            AssertTimestampEditorClearedAfterAdd(market);
        }
        finally { CultureInfo.CurrentCulture = ambient; CultureInfo.CurrentUICulture = ambientUi; }
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    [InlineData("\u2003")]
    public async Task EmptyOptionalExpiryRemainsNullAndOnlyAnAcceptedAddClearsTheEditor(string? expires)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        PrepareTimestampProof(market); market.ProofExpiresUtc = expires!;

        market.AddListingProofCommand.Execute(null);

        Assert.Equal(2, market.ListingProof.Count); Assert.Null(market.ListingProof[1].ExpiresAtUtc);
        AssertTimestampEditorClearedAfterAdd(market);
    }

    [AvaloniaTheory]
    [InlineData("equal-expiry")]
    [InlineData("earlier-expiry")]
    [InlineData("future-observation")]
    public async Task CompleteTimestampSyntaxDoesNotBypassObservationAndExpiryPolicy(string scenario)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        PrepareTimestampProof(market);
        if (scenario == "future-observation")
        {
            market.ProofObservedUtc = DateTimeOffset.UtcNow.AddHours(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            market.ProofExpiresUtc = "";
        }
        else market.ProofExpiresUtc = scenario == "equal-expiry" ? market.ProofObservedUtc : "2000-02-28T12:34:56Z";

        AssertTimestampAddRefusesWithoutChangingDraft(market, "ui.market.proof.utc.required");
    }

    [AvaloniaFact]
    public async Task ObservationWithinExistingFiveMinuteAllowanceCanStillBeAdded()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        PrepareTimestampProof(market); var observed = DateTimeOffset.UtcNow.AddMinutes(1);
        observed = new DateTimeOffset(observed.Year, observed.Month, observed.Day, observed.Hour, observed.Minute, observed.Second, TimeSpan.Zero);
        market.ProofObservedUtc = observed.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture); market.ProofExpiresUtc = "";

        market.AddListingProofCommand.Execute(null);

        Assert.Equal(2, market.ListingProof.Count); Assert.Equal(observed, market.ListingProof[1].ObservedAtUtc);
        AssertTimestampEditorClearedAfterAdd(market);
    }

    [AvaloniaTheory]
    [InlineData("not-ready", "ui.market.proof.ready.kind.required")]
    [InlineData("wrong-kind", "ui.market.proof.ready.kind.required")]
    [InlineData("duplicate-media", "ui.market.proof.unique.limit")]
    [InlineData("proof-limit", "ui.market.proof.unique.limit")]
    [InlineData("empty-description", "ui.market.proof.description.required")]
    [InlineData("description-limit", "ui.market.proof.description.required")]
    public async Task StrictTimestampsRetainExistingProofAdmissionRulesAndAllRejectedInput(string scenario, string status)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var media = PrepareTimestampProof(market);
        switch (scenario)
        {
            case "not-ready": market.UploadedProof = media with { Status = "processing" }; break;
            case "wrong-kind": market.ProofKind = "unknown-kind"; break;
            case "duplicate-media": market.UploadedProof = media with { Id = market.ListingProof[0].MediaId }; break;
            case "proof-limit":
                while (market.ListingProof.Count < 20)
                    market.ListingProof.Add(new("operator-required-kind", Guid.NewGuid(), "Keep existing proof", new(1999, 1, 1, 0, 0, 0, TimeSpan.Zero), null));
                break;
            case "empty-description": market.ProofDescription = " \t "; break;
            case "description-limit": market.ProofDescription = new string('x', 1001); break;
            default: throw new InvalidOperationException("Unknown test scenario.");
        }

        AssertTimestampAddRefusesWithoutChangingDraft(market, status);
    }

    [AvaloniaFact]
    public async Task TwentiethProofIsAcceptedWithoutReplacingEarlierProofOrTruncatingDescription()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var media = PrepareTimestampProof(market); market.ProofDescription = new string('x', 1000);
        while (market.ListingProof.Count < 19)
            market.ListingProof.Add(new("operator-required-kind", Guid.NewGuid(), "Keep existing proof", new(1999, 1, 1, 0, 0, 0, TimeSpan.Zero), null));
        var prior = market.ListingProof.ToArray();

        market.AddListingProofCommand.Execute(null);

        Assert.Equal(20, market.ListingProof.Count);
        for (var index = 0; index < prior.Length; index++) Assert.Same(prior[index], market.ListingProof[index]);
        Assert.Equal(media.Id, market.ListingProof[19].MediaId); Assert.Equal(new string('x', 1000), market.ListingProof[19].Description);
        AssertTimestampEditorClearedAfterAdd(market);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProofAddCannotPublishAfterContextResetOrDisposal(bool dispose)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        PrepareTimestampProof(market);
        if (dispose) market.Dispose(); else session.ProfileChoice = session.Profiles[1];
        var before = market.CaptureDraft().ToJsonString(); var count = market.ListingProof.Count;

        market.AddListingProofCommand.Execute(null);

        Assert.Equal(count, market.ListingProof.Count); Assert.Equal(before, market.CaptureDraft().ToJsonString());
        if (!dispose) { Assert.Empty(market.ListingProof); Assert.Null(market.UploadedProof); Assert.Null(market.Eligibility); }
    }

    private static void SetPendingOwnedProof(DiscoveryViewModel editor, MediaDto media, string description = "  Keep exact proof description  ")
    {
        editor.UploadedProof = media; editor.ProofKind = "operator-required-kind"; editor.ProofDescription = description;
        editor.ProofObservedUtc = "2000-02-29T12:34:56Z"; editor.ProofExpiresUtc = "2000-03-01T12:34:56Z";
    }
    private static void AssertOwnedProofRaw(DiscoveryViewModel editor)
    {
        var raw = MarketCurrentValues(editor, editor.MarketRecovery!);
        Assert.Equal(editor.ProofKind, raw.ProofKind); Assert.Equal(editor.ProofDescription, raw.ProofDescription);
        Assert.Equal(editor.ProofObservedUtc, raw.ProofObservedUtc); Assert.Equal(editor.ProofExpiresUtc, raw.ProofExpiresUtc);
        Assert.Equal(editor.UploadedProof?.Id, raw.UploadedProof?.Id); Assert.Equal(editor.SelectedProof?.MediaId, raw.SelectedProof?.MediaId);
        Assert.Equal(editor.ListingProof.Select(row => row.MediaId), raw.Proof.Select(row => row!.MediaId));
    }

    [AvaloniaTheory] [InlineData("description")] [InlineData("description-aba")] [InlineData("upload")]
    public async Task ActualListingProofAddButtonPreservesNewerBoundTextUploadAndAba(string later)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var media = PrepareTimestampProof(market); var previous = market.ListingProof[0]; var replacement = media with { Id = Guid.NewGuid(), FileName = "later.pdf" };
        var (view, window, originalOwner) = OwnedDiscoveryFixture(market);
        TextBox? description = null; var fired = false;
        NotifyCollectionChangedEventHandler add = (_, args) =>
        {
            if (fired || args.Action != NotifyCollectionChangedAction.Add) return; fired = true;
            if (later == "upload") market.UploadedProof = replacement;
            else { description!.Text = "Later bound proof text"; Assert.Equal(description.Text, market.ProofDescription);
                if (later == "description-aba") { description.Text = "  Keep exact proof description  "; Assert.Equal(description.Text, market.ProofDescription); } }
        };
        Exception? first = null;
        try
        {
            /* The same-editor owned fixture has already shown its real shell. */ Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            foreach (var expander in view.GetVisualDescendants().OfType<Expander>().ToArray()) expander.IsExpanded = true;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            description = view.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "What this proof establishes");
            var list = view.GetVisualDescendants().OfType<ListBox>().Single(control => ReferenceEquals(control.ItemsSource, market.ListingProof));
            var button = view.FindControl<Button>("AddListingProofAction")!;
            Assert.IsType<Innvt.Framework.Avalonia.Presentation.PresentationCommandSlot>(button.Command);
            Assert.True(button.IsEffectivelyEnabled); market.ListingProof.CollectionChanged += add;
            new ButtonAutomationPeer(button).Invoke(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.True(fired); Assert.Equal(2, market.ListingProof.Count); Assert.Same(previous, market.ListingProof[0]); Assert.Same(market.ListingProof, list.ItemsSource);
            var added = market.ListingProof[1]; Assert.Equal(media.Id, added.MediaId); Assert.Equal("  Keep exact proof description  ", added.Description);
            Assert.Equal(new DateTimeOffset(2000, 2, 29, 12, 34, 56, TimeSpan.Zero), added.ObservedAtUtc);
            Assert.Equal(new DateTimeOffset(2000, 3, 1, 12, 34, 56, TimeSpan.Zero), added.ExpiresAtUtc);
            Assert.Same(later == "upload" ? replacement : media, market.UploadedProof);
            Assert.Equal(later == "description" ? "Later bound proof text" : "  Keep exact proof description  ", market.ProofDescription);
            Assert.Equal(market.ProofDescription, description.Text); Assert.Equal("operator-required-kind", market.ProofKind);
            Assert.Equal("2000-02-29T12:34:56Z", market.ProofObservedUtc); Assert.Equal("2000-03-01T12:34:56Z", market.ProofExpiresUtc);
            AssertOwnedProofRaw(market); Assert.Empty(market.MarketSubmissions); Assert.Equal(1, gateway.AccountRequests);
        }
        catch (Exception error) { first = error; }
        finally { market.ListingProof.CollectionChanged -= add; var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first); cleanup.Attempt(window.Close); cleanup.Attempt(originalOwner.Dispose); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaTheory] [InlineData("upload")] [InlineData("upload-aba")] [InlineData("expiry-aba")]
    public async Task ListingProofConsumptionChangingPreservesActualNullableReceiverAndRawAba(string later)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var media = PrepareTimestampProof(market); var replacement = media with { Id = Guid.NewGuid() }; var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != (later == "expiry-aba" ? nameof(market.ProofExpiresUtc) : nameof(market.UploadedProof))) return; fired = true;
            if (later == "expiry-aba") { market.ProofExpiresUtc = "Unfinished newer expiry"; market.ProofExpiresUtc = "2000-03-01T12:34:56Z"; }
            else { market.UploadedProof = replacement; if (later == "upload-aba") market.UploadedProof = media; }
        };
        market.PropertyChanging += changing;
        try { market.AddListingProofCommand.Execute(null); }
        finally { market.PropertyChanging -= changing; }
        Assert.True(fired); Assert.Equal(2, market.ListingProof.Count);
        Assert.Same(later == "expiry-aba" ? null : later == "upload-aba" ? media : replacement, market.UploadedProof);
        Assert.Equal("operator-required-kind", market.ProofKind); Assert.Equal("  Keep exact proof description  ", market.ProofDescription);
        Assert.Equal("2000-02-29T12:34:56Z", market.ProofObservedUtc); Assert.Equal("2000-03-01T12:34:56Z", market.ProofExpiresUtc); AssertOwnedProofRaw(market);
    }

    [AvaloniaTheory] [InlineData("actor-aba")] [InlineData("editor")] [InlineData("stop")]
    public async Task ListingProofConsumptionRetiresAcrossOriginalActorEditorAndStop(string retirement)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var media = PrepareTimestampProof(market); var replacement = media with { Id = Guid.NewGuid() }; var profile = session.CurrentProfile; var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(market.UploadedProof)) return; fired = true;
            if (retirement == "actor-aba") { session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile; }
            else if (retirement == "editor") market.ClearPrivateContext(); else market.Dispose();
            if (retirement != "stop") SetPendingOwnedProof(market, replacement, "Later owner proof text");
        };
        market.PropertyChanging += changing;
        try { market.AddListingProofCommand.Execute(null); }
        finally { market.PropertyChanging -= changing; }
        Assert.True(fired); Assert.Same(retirement == "stop" ? media : replacement, market.UploadedProof);
        Assert.Equal(retirement == "stop" ? "  Keep exact proof description  " : "Later owner proof text", market.ProofDescription);
        Assert.Equal("operator-required-kind", market.ProofKind); Assert.Equal("2000-02-29T12:34:56Z", market.ProofObservedUtc);
        Assert.Equal(retirement == "editor" ? 0 : 2, market.ListingProof.Count);
        if (retirement != "stop") AssertOwnedProofRaw(market);
        Assert.Empty(market.MarketSubmissions); Assert.Equal(1, gateway.AccountRequests);
    }

    [AvaloniaTheory] [InlineData("collection")] [InlineData("changing")] [InlineData("changed")]
    public async Task ListingProofAddRawFirstKeepsAppendedPrefixWithoutReplayingConsumption(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session);
        var media = PrepareTimestampProof(market); var first = new IOException("Original proof Add observer");
        NotifyCollectionChangedEventHandler added = (_, _) => { if (boundary == "collection") throw first; };
        PropertyChangingEventHandler changing = (_, args) => { if (boundary == "changing" && args.PropertyName == nameof(market.UploadedProof)) throw first; };
        PropertyChangedEventHandler changed = (_, args) => { if (boundary == "changed" && args.PropertyName == nameof(market.UploadedProof)) throw first; };
        market.ListingProof.CollectionChanged += added; market.PropertyChanging += changing; market.PropertyChanged += changed;
        try { Assert.Same(first, Assert.Throws<IOException>(() => market.AddListingProofCommand.Execute(null))); }
        finally { market.ListingProof.CollectionChanged -= added; market.PropertyChanging -= changing; market.PropertyChanged -= changed; }
        Assert.Equal(2, market.ListingProof.Count); Assert.Equal(media.Id, market.ListingProof[1].MediaId); Assert.Same(boundary == "changed" ? null : media, market.UploadedProof);
        Assert.Equal("  Keep exact proof description  ", market.ProofDescription); Assert.Equal("2000-03-01T12:34:56Z", market.ProofExpiresUtc); AssertOwnedProofRaw(market);
        var previous = market.ListingProof.ToArray(); SetPendingOwnedProof(market, media with { Id = Guid.NewGuid() }); market.AddListingProofCommand.Execute(null);
        Assert.Equal(3, market.ListingProof.Count); Assert.Same(previous[0], market.ListingProof[0]); Assert.Same(previous[1], market.ListingProof[1]);
        AssertTimestampEditorClearedAfterAdd(market); AssertOwnedProofRaw(market); Assert.Empty(market.MarketSubmissions); Assert.Equal(1, gateway.AccountRequests);
    }

    [AvaloniaFact] public async Task ListingProofAddRetainsOriginalNonEditingBusyAdmissionAndExactClearOrder()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); Assert.False(market.IsEditing); market.IsBusy = true;
        market.Eligibility = new(Guid.NewGuid(), 1, "evidence-required", "Fixture policy", "policy", "1", ["operator-required-kind"], [], []);
        var media = new MediaDto { Id = Guid.NewGuid(), Status = "ready", FileName = "proof.pdf" }; SetPendingOwnedProof(market, media);
        var order = new List<string>(); PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName is nameof(market.UploadedProof) or nameof(market.ProofExpiresUtc) or nameof(market.ProofObservedUtc) or nameof(market.ProofDescription) or nameof(market.ProofKind)) order.Add(args.PropertyName); };
        market.PropertyChanged += changed;
        try { market.AddListingProofCommand.Execute(null); }
        finally { market.PropertyChanged -= changed; }
        Assert.Single(market.ListingProof); Assert.True(market.IsBusy); AssertTimestampEditorClearedAfterAdd(market);
        Assert.Equal(new[] { nameof(market.UploadedProof), nameof(market.ProofExpiresUtc), nameof(market.ProofObservedUtc), nameof(market.ProofDescription), nameof(market.ProofKind) }, order);
        AssertOwnedProofRaw(market); Assert.Equal(1, gateway.AccountRequests);
    }

    [AvaloniaFact] public async Task ListingProofAddNeverReusesAnAcceptedRawCopyAfterCaptureIsHeld()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review, 1); var accepted = MarketStamp(market.MarketRecovery!);
        market.Eligibility = new(Guid.NewGuid(), 1, "evidence-required", "Fixture policy", "policy", "1", ["operator-required-kind"], [], []);
        var media = new MediaDto { Id = Guid.NewGuid(), Status = "ready", FileName = "proof.pdf" }; SetPendingOwnedProof(market, media); var first = market.FirstMarketCaptureFailure;
        Assert.NotNull(first); market.AddListingProofCommand.Execute(null);
        Assert.Equal(media.Id, Assert.Single(market.ListingProof).MediaId); Assert.Same(accepted, MarketStamp(market.MarketRecovery!));
        Assert.Same(first, market.FirstMarketCaptureFailure); Assert.NotNull(market.MarketCaptureFailure); AssertTimestampEditorClearedAfterAdd(market);
        await market.SaveDraftCommand.ExecuteAsync(null); Assert.Empty(market.MarketSubmissions); Assert.Equal(1, gateway.AccountRequests);
    }

    [AvaloniaFact] public async Task ActualListingProofRemoveButtonPreservesNewerStockListSelection()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session); PrepareTimestampProof(market);
        var a = market.ListingProof[0]; var b = a with { MediaId = Guid.NewGuid(), Description = "Still-present B" }; market.ListingProof.Add(b); market.SelectedProof = a;
        var (view, window, originalOwner) = OwnedDiscoveryFixture(market);
        ListBox? list = null; var fired = false; NotifyCollectionChangedEventHandler removed = (_, args) => { if (fired || args.Action != NotifyCollectionChangedAction.Remove) return; fired = true; list!.SelectedItem = b; Assert.Same(b, market.SelectedProof); };
        Exception? first = null;
        try
        {
            /* The same-editor owned fixture has already shown its real shell. */ Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); foreach (var expander in view.GetVisualDescendants().OfType<Expander>().ToArray()) expander.IsExpanded = true;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); list = view.GetVisualDescendants().OfType<ListBox>().Single(control => ReferenceEquals(control.ItemsSource, market.ListingProof));
            Assert.Same(a, list.SelectedItem);             var button = view.FindControl<Button>("RemoveListingProofAction")!;
            Assert.IsType<Innvt.Framework.Avalonia.Presentation.PresentationCommandSlot>(button.Command);
            market.ListingProof.CollectionChanged += removed; new ButtonAutomationPeer(button).Invoke(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.True(fired); Assert.Same(b, Assert.Single(market.ListingProof)); Assert.Same(b, market.SelectedProof); Assert.Same(b, list.SelectedItem); AssertOwnedProofRaw(market);
        }
        catch (Exception error) { first = error; }
        finally { market.ListingProof.CollectionChanged -= removed; var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first); cleanup.Attempt(window.Close); cleanup.Attempt(originalOwner.Dispose); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ListingProofRemovePreservesOriginalSelectionAbaAtCollectionOrPrebackingCallback(bool changingBoundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session); PrepareTimestampProof(market);
        var a = market.ListingProof[0]; var b = a with { MediaId = Guid.NewGuid() }; market.ListingProof.Add(b); market.SelectedProof = a; var fired = false;
        void Later() { if (fired) return; fired = true; market.SelectedProof = b; market.SelectedProof = a; }
        NotifyCollectionChangedEventHandler remove = (_, args) => { if (!changingBoundary && args.Action == NotifyCollectionChangedAction.Remove) Later(); };
        PropertyChangingEventHandler changing = (_, args) => { if (changingBoundary && args.PropertyName == nameof(market.SelectedProof)) Later(); };
        market.ListingProof.CollectionChanged += remove; market.PropertyChanging += changing;
        try { market.RemoveListingProofCommand.Execute(null); }
        finally { market.ListingProof.CollectionChanged -= remove; market.PropertyChanging -= changing; }
        Assert.True(fired); Assert.Same(b, Assert.Single(market.ListingProof)); Assert.Same(a, market.SelectedProof); AssertOwnedProofRaw(market);
    }

    [AvaloniaTheory] [InlineData("actor-aba")] [InlineData("editor")] [InlineData("stop")]
    public async Task ListingProofRemoveRetainsLaterContextOrStopsWithoutAnOldNullPublication(string retirement)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session); PrepareTimestampProof(market);
        var a = market.ListingProof[0]; var b = a with { MediaId = Guid.NewGuid() }; market.ListingProof.Add(b); market.SelectedProof = a; var profile = session.CurrentProfile; var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(market.SelectedProof)) return; fired = true;
            if (retirement == "actor-aba") { session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile; }
            else if (retirement == "editor") market.ClearPrivateContext(); else market.Dispose();
            if (retirement != "stop") market.SelectedProof = b;
        };
        market.PropertyChanging += changing;
        try { market.RemoveListingProofCommand.Execute(null); }
        finally { market.PropertyChanging -= changing; }
        Assert.True(fired); Assert.Same(retirement == "stop" ? a : b, market.SelectedProof);
        if (retirement == "editor") Assert.Empty(market.ListingProof); else Assert.Same(b, Assert.Single(market.ListingProof));
        if (retirement != "stop") AssertOwnedProofRaw(market);
    }

    [AvaloniaTheory] [InlineData("none")] [InlineData("equal-nonmember")] [InlineData("missing")]
    public async Task ListingProofRemovePreservesOriginalNullNonmemberAndFirstValueMatchSemantics(string selection)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session); PrepareTimestampProof(market);
        var original = market.ListingProof[0]; market.SelectedProof = null;
        if (selection != "none") market.SelectedProof = selection == "equal-nonmember" ? original with { } : original with { MediaId = Guid.NewGuid() };
        if (selection == "equal-nonmember") { Assert.NotSame(original, market.SelectedProof); Assert.Equal(original, market.SelectedProof); }
        var notices = 0; PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName == nameof(market.SelectedProof)) notices++; }; market.PropertyChanged += changed;
        try { market.RemoveListingProofCommand.Execute(null); }
        finally { market.PropertyChanged -= changed; }
        Assert.Null(market.SelectedProof); Assert.Equal(selection == "equal-nonmember" ? 0 : 1, market.ListingProof.Count);
        Assert.Equal(selection == "none" ? 0 : 1, notices); AssertOwnedProofRaw(market);
    }

    [AvaloniaTheory] [InlineData("collection")] [InlineData("changing")] [InlineData("changed")]
    public async Task ListingProofRemoveRawFirstKeepsExactRemovedPrefixAndSelectionReceipt(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var market = MarketEditor(session, review); PrepareMarketEligibilityEditor(market, session); PrepareTimestampProof(market);
        var a = market.ListingProof[0]; var b = a with { MediaId = Guid.NewGuid() }; market.ListingProof.Add(b); market.SelectedProof = a; var first = new IOException("Original proof Remove observer");
        NotifyCollectionChangedEventHandler removed = (_, _) => { if (boundary == "collection") throw first; };
        PropertyChangingEventHandler changing = (_, args) => { if (boundary == "changing" && args.PropertyName == nameof(market.SelectedProof)) throw first; };
        PropertyChangedEventHandler changed = (_, args) => { if (boundary == "changed" && args.PropertyName == nameof(market.SelectedProof)) throw first; };
        market.ListingProof.CollectionChanged += removed; market.PropertyChanging += changing; market.PropertyChanged += changed;
        try { Assert.Same(first, Assert.Throws<IOException>(() => market.RemoveListingProofCommand.Execute(null))); }
        finally { market.ListingProof.CollectionChanged -= removed; market.PropertyChanging -= changing; market.PropertyChanged -= changed; }
        Assert.Same(b, Assert.Single(market.ListingProof)); Assert.Same(boundary == "changed" ? null : a, market.SelectedProof); AssertOwnedProofRaw(market);
        market.RemoveListingProofCommand.Execute(null); Assert.Same(b, Assert.Single(market.ListingProof)); Assert.Null(market.SelectedProof); AssertOwnedProofRaw(market);
    }

    private static MediaDto PrepareTimestampProof(DiscoveryViewModel market)
    {
        var listing = market.Listing!;
        market.Eligibility = new(listing.Id, listing.Revision, "evidence-required", "Actual proof policy", "policy", "1",
            ["operator-required-kind"], [], []);
        var original = new ListingEvidenceInput("operator-required-kind", Guid.NewGuid(), "Existing private proof",
            new(1999, 1, 1, 0, 0, 0, TimeSpan.Zero), null);
        market.ListingProof.Add(original); market.SelectedProof = original;
        var media = new MediaDto { Id = Guid.NewGuid(), Status = "ready", ContentType = "application/pdf", FileName = "actual-proof.pdf" };
        market.UploadedProof = media; market.ProofKind = "operator-required-kind"; market.ProofDescription = "  Keep exact proof description  ";
        market.ProofObservedUtc = "2000-02-29T12:34:56Z"; market.ProofExpiresUtc = "2000-03-01T12:34:56Z";
        return media;
    }

    private static void AssertTimestampAddRefusesWithoutChangingDraft(DiscoveryViewModel market, string status)
    {
        var raw = market.CaptureDraft().ToJsonString(); var media = market.UploadedProof; var eligibility = market.Eligibility;
        var proof = market.ListingProof.ToArray(); var selected = market.SelectedProof;

        market.AddListingProofCommand.Execute(null);

        Assert.Equal(AppText.Get(status), market.Status); Assert.Equal(raw, market.CaptureDraft().ToJsonString());
        Assert.Same(media, market.UploadedProof); Assert.Same(eligibility, market.Eligibility); Assert.Same(selected, market.SelectedProof);
        Assert.Equal(proof.Length, market.ListingProof.Count);
        for (var index = 0; index < proof.Length; index++) Assert.Same(proof[index], market.ListingProof[index]);
    }

    private static void AssertTimestampEditorClearedAfterAdd(DiscoveryViewModel market)
    {
        Assert.Null(market.UploadedProof); Assert.Equal("", market.ProofKind); Assert.Equal("", market.ProofDescription);
        Assert.Equal("", market.ProofObservedUtc); Assert.Equal("", market.ProofExpiresUtc);
    }
}
