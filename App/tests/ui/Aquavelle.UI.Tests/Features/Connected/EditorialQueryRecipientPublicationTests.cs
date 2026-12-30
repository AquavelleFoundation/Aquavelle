// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual maintained command/session/publication owners with synthetic Gateway only. ALL UNRUN.
public sealed partial class CloudSessionTests
{
    private static KnowledgeSourceDto EditorialSource() => new("crossref", "Crossref", "configured", "Metadata", "Paper rights remain separate", null)
    { QueryRecipient = new(1, "crossref", "https://editorial.invalid", "https", true, new string('a', 64)) };
    private static EditorialQueryChoice PrepareEditorialQuery(IngestionReviewViewModel vm)
    {
        var source = EditorialSource(); vm.Sources.Add(source); vm.Source = source; vm.Query = "original query";
        var choice = Assert.IsType<EditorialQueryChoice>(vm.QueryReview); choice.IsAccepted = true; Assert.True(choice.IsAccepted); return choice;
    }
    [AvaloniaFact]
    public async Task Editorial_legacy_missing_recipient_and_orphan_same_value_source_cannot_dispatch()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var vm = new IngestionReviewViewModel(session); var calls = 0; gateway.Route = (_, _) => { calls++; throw new InvalidOperationException("No reviewed query"); };
        var legacy = EditorialSource() with { QueryRecipient = null }; vm.Sources.Add(legacy); vm.Source = legacy; vm.Query = "private query";
        Assert.Null(vm.QueryReview); await vm.FetchCommand.ExecuteAsync(null); Assert.Null(vm.LastFetchRequest); Assert.Equal(0, calls);
        var owned = PrepareEditorialQuery(vm); vm.Sources[vm.Sources.IndexOf(vm.Source!)] = vm.Source! with { };
        owned.IsAccepted = true; Assert.False(owned.IsAccepted); await vm.FetchCommand.ExecuteAsync(null); Assert.Equal(0, calls);
    }
    [AvaloniaTheory] [InlineData("query")] [InlineData("source")] [InlineData("roster")] [InlineData("profile")] [InlineData("account")]
    public async Task Editorial_retained_checkbox_cannot_rearm_after_source_query_or_actor_aba(string operand)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var vm = new IngestionReviewViewModel(session); var original = PrepareEditorialQuery(vm); var calls = 0;
        gateway.Route = (_, _) => { calls++; throw new InvalidOperationException("Old review cannot POST"); };
        if (operand == "query") { vm.Query = "later"; vm.Query = "original query"; }
        else if (operand == "source") { var source = vm.Source; vm.Source = null; vm.Source = source; }
        else if (operand == "roster") { var source = vm.Source!; vm.Sources.Remove(source); vm.Sources.Add(source); }
        else if (operand == "profile") { var profile = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile; }
        else { var account = session.Account; session.Account = account! with { DisplayName = "other" }; session.Account = account; }
        original.IsAccepted = true; Assert.False(original.IsAccepted); await vm.FetchCommand.ExecuteAsync(null); Assert.Equal(0, calls);
    }
    [AvaloniaFact]
    public async Task Editorial_exact_recipient_is_submitted_once_and_actual_full_task_and_return_are_retained()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var vm = new IngestionReviewViewModel(session); var choice = PrepareEditorialQuery(vm); KnowledgeFetchInput? sent = null; var calls = 0;
        gateway.Route = async (request, ct) => { calls++; Assert.Equal("/api/v1/content/ingestion/fetch", request.RequestUri!.AbsolutePath);
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeFetchInput);
            return PresentationJson(new[] { PostProposal(Guid.NewGuid(), "received") }, PlatformJsonContext.Default.IngestionProposalDtoArray); };
        var original = vm.FetchCommand.ExecuteAsync(null); await original; var work = vm.LastFetchRequest!;
        Assert.Same(original, work.OriginalRequestTask); Assert.True(work.ActualPostTask!.IsCompletedSuccessfully); Assert.True(work.ResponseReturned);
        Assert.Equal(choice.Recipient, sent!.ReviewedRecipient); Assert.NotSame(choice.Recipient, sent.ReviewedRecipient); Assert.Equal("original query", sent.Query);
        Assert.Single(vm.Proposals); Assert.False(choice.IsAccepted); choice.IsAccepted = true; await vm.FetchCommand.ExecuteAsync(null); Assert.Equal(1, calls);
    }
    [AvaloniaFact]
    public async Task Editorial_failed_refresh_retains_original_GET_failure_but_cannot_leave_old_consent_current()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var vm = new IngestionReviewViewModel(session); var old = PrepareEditorialQuery(vm); var first = new HttpRequestException("Metadata unavailable");
        gateway.Route = (_, _) => throw first; var original = vm.LoadSourcesCommand.ExecuteAsync(null); await original;
        Assert.Same(original, vm.LastSourceRead!.FullTask); Assert.Same(first, vm.LastSourceRead.Failure); Assert.Null(vm.QueryReview);
        old.IsAccepted = true; Assert.False(old.IsAccepted); Assert.Equal("original query", vm.Query);
    }
    [AvaloniaFact]
    public async Task Editorial_pending_catalogue_cannot_publish_after_exact_busy_owner_transfer()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var vm = new IngestionReviewViewModel(session); var entered = PresentationSignal(); var release = PresentationSignal(); var calls = 0;
        gateway.Route = async (request, _) => { calls++; if (request.RequestUri!.AbsolutePath.EndsWith("/sources", StringComparison.Ordinal))
            { entered.TrySetResult(); await release.Task; return PresentationJson(new[] { EditorialSource() }, PlatformJsonContext.Default.KnowledgeSourceDtoArray); }
            return PresentationJson(new Page<IngestionProposalDto>([], null, 0), PlatformJsonContext.Default.IngestionProposalPage); };
        var original = vm.LoadSourcesCommand.ExecuteAsync(null); Task? later = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); vm.IsBusy = false;
            later = vm.RefreshCommand.ExecuteAsync(null); await later; vm.Status = "new owner"; }
        finally { release.TrySetResult(); await original; if (later is not null) await later; }
        Assert.NotNull(vm.LastSourceRead!.Returned); Assert.Empty(vm.Sources); Assert.Equal("new owner", vm.Status); Assert.Equal(2, calls);
    }
    [AvaloniaFact]
    public async Task Editorial_late_POST_return_survives_retired_presentation_without_overwriting_new_query_or_rows()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var vm = new IngestionReviewViewModel(session); PrepareEditorialQuery(vm); var entered = PresentationSignal(); var release = PresentationSignal();
        gateway.Route = async (_, _) => { entered.TrySetResult(); await release.Task; return PresentationJson(new[] { PostProposal(Guid.NewGuid(), "old-return") }, PlatformJsonContext.Default.IngestionProposalDtoArray); };
        var original = vm.FetchCommand.ExecuteAsync(null);
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); vm.Query = "new raw query";
            vm.Proposals.Add(PostProposal(Guid.NewGuid(), "new row")); vm.Status = "new presentation"; }
        finally { release.TrySetResult(); await original; }
        Assert.Same(original, vm.LastFetchRequest!.OriginalRequestTask); Assert.True(vm.LastFetchRequest.ResponseReturned); Assert.True(vm.LastFetchRequest.PublicationRetired);
        Assert.Equal("old-return", Assert.Single(vm.LastFetchRequest.ActualReturnedValue!).Identifier); Assert.Equal("new row", Assert.Single(vm.Proposals).Identifier);
        Assert.Equal("new raw query", vm.Query); Assert.Equal("new presentation", vm.Status);
    }
    [AvaloniaFact]
    public async Task Editorial_checkbox_borrowed_changing_failure_or_reentry_never_approves_an_old_query()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var vm = new IngestionReviewViewModel(session); var row = PrepareEditorialQuery(vm); row.IsAccepted = false;
        var first = new IOException("Original checkbox callback"); PropertyChangingEventHandler throwing = (_, _) => throw first;
        row.PropertyChanging += throwing; try { Assert.Same(first, Assert.Throws<IOException>(() => row.IsAccepted = true)); } finally { row.PropertyChanging -= throwing; }
        Assert.False(row.IsAccepted); PropertyChangingEventHandler replacement = (_, _) => { vm.Query = "B"; vm.Query = "original query"; };
        row.PropertyChanging += replacement; try { row.IsAccepted = true; } finally { row.PropertyChanging -= replacement; } Assert.False(row.IsAccepted);
    }
    [AvaloniaFact]
    public async Task Editorial_roster_Count_failure_before_CollectionChanged_cannot_revive_a_removed_and_readded_review()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var vm = new IngestionReviewViewModel(session); var choice = PrepareEditorialQuery(vm); var source = vm.Source!;
        var first = new IOException("Actual Count observer"); var notices = (INotifyPropertyChanged)vm.Sources;
        PropertyChangedEventHandler throwing = (_, e) => { if (e.PropertyName == "Count") throw first; };
        notices.PropertyChanged += throwing;
        try
        {
            Assert.Same(first, Assert.Throws<IOException>(() => vm.Sources.Remove(source))); Assert.DoesNotContain(source, vm.Sources);
            Assert.Same(first, Assert.Throws<IOException>(() => vm.Sources.Add(source))); Assert.Contains(source, vm.Sources);
        }
        finally { notices.PropertyChanged -= throwing; }
        choice.IsAccepted = true; Assert.False(choice.IsAccepted); Assert.Null(vm.QueryReview);
        var calls = 0; gateway.Route = (_, _) => { calls++; throw new IOException("No revived request"); };
        await vm.FetchCommand.ExecuteAsync(null); Assert.Equal(0, calls);
    }

}
