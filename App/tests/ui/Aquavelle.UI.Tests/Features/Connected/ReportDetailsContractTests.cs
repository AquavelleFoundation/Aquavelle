// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using SelectionComboBox = Aquavelle.Presentation.Controls.SelectionComboBox;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    public static IEnumerable<object[]> CanonicalReportCases() =>
        from client in new[] { "community", "documents", "discovery" }
        from reason in ReportSubmissionRules.Reasons
        select new object[] { client, reason };

    public static IEnumerable<object[]> InvalidReportCases() =>
        from client in new[] { "community", "documents", "discovery" }
        from kind in new[] { "unsupported-reason", "empty-details", "whitespace-details", "nul-details", "over-graphemes", "over-bytes" }
        select new object[] { client, kind };

    [AvaloniaTheory]
    [MemberData(nameof(CanonicalReportCases))]
    public async Task AllThreeReportingClientsAcceptCanonicalReasonsAndNonemptyUnicodeDetails(string client, string reason)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        var details = "Report details with grapheme cluster 👩‍👩‍👧‍👦 and combining e\u0301";
        string? capturedBody = null; string? capturedPath = null; var calls = 0;
        http.Route = async (request, ct) =>
        {
            calls++;
            capturedPath = request.RequestUri!.AbsolutePath;
            capturedBody = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };

        if (client == "community")
        {
            using var vm = GroveEditor(session, review); GroveDestination(vm, session);
            var post = GrovePost(vm, session, "reported post"); vm.SelectedPost = post;
            vm.ReportReason = reason; vm.ReportDetails = details;
            await vm.ReportPostCommand.ExecuteAsync(null);
            Assert.Equal($"/api/v1/community/posts/{post.Id:D}/report", capturedPath);
            Assert.Equal(AppText.Get("ui.post.reported.for.moderation"), vm.Status);
        }
        else if (client == "documents")
        {
            using var vm = new DocumentsViewModel(session, review,
                new AppLocaleService(Path.Combine(_directory, "report-doc-" + Guid.NewGuid().ToString("N") + ".json")),
                new NoFiles(), new IntentPlayback(), ["knowledge"]);
            var doc = ReviewerRootDocument(session.CurrentProfile!.Id); vm.Selected = doc;
            vm.ReportReason = reason; vm.ReportDetails = details;
            await vm.ReportCommand.ExecuteAsync(null);
            Assert.Equal($"/api/v1/content/documents/{doc.Id:D}/report", capturedPath);
            Assert.Equal(AppText.Get("ui.report.submitted.for.moderation"), vm.Status);
        }
        else
        {
            using var vm = HavenEditor(session, review);
            var place = HavenReturned(session); vm.Place = place;
            vm.ReportReason = reason; vm.ReportDetails = details;
            await vm.ReportPlaceCommand.ExecuteAsync(null);
            Assert.Equal($"/api/v1/app-services/places/{place.Id:D}/report", capturedPath);
            Assert.Equal(AppText.Get("ui.place.reported.for.curation.review"), vm.Status);
        }

        Assert.Equal(1, calls);
        using var json = JsonDocument.Parse(capturedBody!);
        Assert.Equal(reason, json.RootElement.GetProperty("reason").GetString());
        Assert.Equal(details, json.RootElement.GetProperty("details").GetString());
    }

    [AvaloniaTheory]
    [MemberData(nameof(InvalidReportCases))]
    public async Task AllThreeReportingClientsRefuseMissingDetailsOrUnsupportedReasonBeforeTransportWithoutMutatingRaw(string client, string kind)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        var calls = 0; http.Route = (_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); };

        var rawReason = kind == "unsupported-reason" ? "legacy-unsupported-reason" : "safety";
        var rawDetails = kind switch
        {
            "empty-details" => "",
            "whitespace-details" => "   \t\r\n  ",
            "nul-details" => "Has\0nul",
            "over-graphemes" => new string('a', 2001),
            "over-bytes" => string.Concat(Enumerable.Repeat("e\u0301\u0302\u0303\u0304", 1000)),
            _ => "Valid non-empty report details"
        };
        var expectedStatus = AppText.Get(kind == "unsupported-reason" ? "ui.report.reason.required" : "ui.report.details.required");

        if (client == "community")
        {
            using var vm = GroveEditor(session, review); GroveDestination(vm, session);
            vm.SelectedPost = GrovePost(vm, session, "target post");
            vm.ReportReason = rawReason; vm.ReportDetails = rawDetails;
            await vm.ReportPostCommand.ExecuteAsync(null);
            Assert.Equal(expectedStatus, vm.Status);
            Assert.Equal(rawReason, vm.ReportReason); Assert.Equal(rawDetails, vm.ReportDetails);
        }
        else if (client == "documents")
        {
            using var vm = new DocumentsViewModel(session, review,
                new AppLocaleService(Path.Combine(_directory, "report-invalid-doc-" + Guid.NewGuid().ToString("N") + ".json")),
                new NoFiles(), new IntentPlayback(), ["knowledge"]);
            vm.Selected = ReviewerRootDocument(session.CurrentProfile!.Id);
            vm.ReportReason = rawReason; vm.ReportDetails = rawDetails;
            await vm.ReportCommand.ExecuteAsync(null);
            Assert.Equal(expectedStatus, vm.Status);
            Assert.Equal(rawReason, vm.ReportReason); Assert.Equal(rawDetails, vm.ReportDetails);
        }
        else
        {
            using var vm = HavenEditor(session, review);
            vm.Place = HavenReturned(session);
            vm.ReportReason = rawReason; vm.ReportDetails = rawDetails;
            await vm.ReportPlaceCommand.ExecuteAsync(null);
            Assert.Equal(expectedStatus, vm.Status);
            Assert.Equal(rawReason, vm.ReportReason); Assert.Equal(rawDetails, vm.ReportDetails);
        }

        Assert.Equal(0, calls);
    }

    [AvaloniaTheory]
    [InlineData("community")]
    [InlineData("documents")]
    [InlineData("discovery")]
    public async Task ReportDetailsAbaBeforeBusyCancelsSubmissionAndSignOutClearsBothReportFields(string client)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        var calls = 0; http.Route = (_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); };
        var fired = false;

        if (client == "community")
        {
            using var vm = GroveEditor(session, review); GroveDestination(vm, session);
            vm.SelectedPost = GrovePost(vm, session, "target post");
            vm.ReportReason = "safety"; vm.ReportDetails = "Original details";
            PropertyChangingEventHandler handler = (_, e) =>
            {
                if (fired || e.PropertyName != nameof(vm.IsBusy)) return; fired = true;
                var value = vm.ReportDetails; vm.ReportDetails = "Intervening details"; vm.ReportDetails = value;
            };
            vm.PropertyChanging += handler;
            try { await vm.ReportPostCommand.ExecuteAsync(null); }
            finally { vm.PropertyChanging -= handler; }
            Assert.True(fired); Assert.Equal(0, calls);
            vm.ClearPrivateContext();
            Assert.Equal("", vm.ReportReason); Assert.Equal("", vm.ReportDetails);
        }
        else if (client == "documents")
        {
            using var vm = new DocumentsViewModel(session, review,
                new AppLocaleService(Path.Combine(_directory, "report-aba-doc-" + Guid.NewGuid().ToString("N") + ".json")),
                new NoFiles(), new IntentPlayback(), ["knowledge"]);
            vm.Selected = ReviewerRootDocument(session.CurrentProfile!.Id);
            vm.ReportReason = "rights"; vm.ReportDetails = "Original details";
            PropertyChangingEventHandler handler = (_, e) =>
            {
                if (fired || e.PropertyName != nameof(vm.IsBusy)) return; fired = true;
                var value = vm.ReportDetails; vm.ReportDetails = "Intervening details"; vm.ReportDetails = value;
            };
            vm.PropertyChanging += handler;
            try { await vm.ReportCommand.ExecuteAsync(null); }
            finally { vm.PropertyChanging -= handler; }
            Assert.True(fired); Assert.Equal(0, calls);
            vm.ClearPrivateContext();
            Assert.Equal("", vm.ReportReason); Assert.Equal("", vm.ReportDetails);
        }
        else
        {
            using var vm = HavenEditor(session, review);
            vm.Place = HavenReturned(session);
            vm.ReportReason = "misinformation"; vm.ReportDetails = "Original details";
            PropertyChangingEventHandler handler = (_, e) =>
            {
                if (fired || e.PropertyName != nameof(vm.IsBusy)) return; fired = true;
                var value = vm.ReportDetails; vm.ReportDetails = "Intervening details"; vm.ReportDetails = value;
            };
            vm.PropertyChanging += handler;
            try { await vm.ReportPlaceCommand.ExecuteAsync(null); }
            finally { vm.PropertyChanging -= handler; }
            Assert.True(fired); Assert.Equal(0, calls);
            vm.ClearPrivateContext();
            Assert.Equal("", vm.ReportReason); Assert.Equal("", vm.ReportDetails);
        }
    }

    [AvaloniaFact]
    public async Task AllThreeReportingViewsBindReasonChoiceAndDetailsInputWhileRetainingUnsupportedRawReason()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);

        using var communityVm = GroveEditor(session, review); GroveDestination(communityVm, session);
        communityVm.SelectedPost = GrovePost(communityVm, session, "post");
        communityVm.ReportReason = "unsupported-legacy"; communityVm.ReportDetails = "Community details";

        using var documentsVm = new DocumentsViewModel(session, review,
            new AppLocaleService(Path.Combine(_directory, "report-view-doc-" + Guid.NewGuid().ToString("N") + ".json")),
            new NoFiles(), new IntentPlayback(), ["knowledge"]);
        documentsVm.Selected = ReviewerRootDocument(session.CurrentProfile!.Id);
        documentsVm.ReportReason = "unsupported-legacy"; documentsVm.ReportDetails = "Document details";

        using var discoveryVm = HavenEditor(session, review);
        discoveryVm.Place = HavenReturned(session);
        discoveryVm.ReportReason = "unsupported-legacy"; discoveryVm.ReportDetails = "Discovery details";

        void VerifyView(Control view, object vm, string expectedReasonName, string expectedDetailsName, string expectedDetailsText, string expectedReportButtonName)
        {
            view.DataContext = vm;
            var window = new Window { Width = 800, Height = 900, Content = view };
            try
            {
                window.Show();
                var combo = view.GetVisualDescendants().OfType<SelectionComboBox>()
                    .FirstOrDefault(x => string.Equals(Avalonia.Automation.AutomationProperties.GetName(x), AppText.Get(expectedReasonName), StringComparison.Ordinal))
                    ?? view.GetLogicalDescendants().OfType<SelectionComboBox>()
                        .First(x => ReferenceEquals(x.ItemsSource, ReportSubmissionRules.Reasons));
                Assert.Equal(ReportSubmissionRules.Reasons, combo.ItemsSource);
                var box = view.GetLogicalDescendants().OfType<TextBox>()
                    .First(x => string.Equals(x.Text, expectedDetailsText, StringComparison.Ordinal));
                Assert.True(box.AcceptsReturn);
                Assert.Equal(AppText.Get(expectedDetailsName), Avalonia.Automation.AutomationProperties.GetName(box));
                var button = view.FindControl<Button>(expectedReportButtonName);
                Assert.NotNull(button);
                Assert.Contains("primary", button.Classes);
            }
            finally
            {
                window.Close();
                view.DataContext = null;
            }
        }

        VerifyView(new CommunityView(), communityVm, "ui.post.report.reason", "ui.post.report.details", "Community details", "ReportPostAction");
        Assert.Equal("unsupported-legacy", communityVm.ReportReason);

        VerifyView(new DocumentsView(), documentsVm, "ui.content.report.reason", "ui.content.report.details", "Document details", "ReportAction");
        Assert.Equal("unsupported-legacy", documentsVm.ReportReason);

        VerifyView(new DiscoveryView(), discoveryVm, "ui.place.report.reason", "ui.place.report.details", "Discovery details", "ReportPlaceAction");
        Assert.Equal("unsupported-legacy", discoveryVm.ReportReason);
    }
}
