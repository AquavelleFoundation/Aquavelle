// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Authored managed public-command/transport-substitution cases only. UNRUN_NOT_COMPILED.
// No real server, provider, model, native resource or durable recovery is exercised.
public sealed partial class CloudSessionTests
{
    private sealed record AssistantReadRows(ProviderCapabilities[] Providers, ConnectorInstance[] Connectors,
        AssistantConversationDto[] Conversations, AssistantRunHistoryDto[] History);
    private static AssistantReadRows ReadRows(string prefix, Guid profile, Guid? run = null)
    {
        var time = new DateTimeOffset(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);
        return new(
            [new() { Id = prefix + "-one", Available = true }, new() { Id = prefix + "-two" }],
            [new(Guid.NewGuid(), profile, "mqtt", prefix + "-one", "offline", []),
                new(Guid.NewGuid(), profile, "mqtt", prefix + "-two", "offline", [])],
            [new(Guid.NewGuid(), prefix + "-one", time, null), new(Guid.NewGuid(), prefix + "-two", time, null)],
            [new(run ?? Guid.NewGuid(), "fixture", prefix + "-one", "en", "completed", time, time, []),
                new(Guid.NewGuid(), "fixture", prefix + "-two", "en", "failed", time, time, [])]);
    }
    private static Task ReadAssistant(ConnectedAssistantViewModel editor, string kind) => kind switch
    {
        "providers" => editor.RefreshAsync(), "connectors" => editor.LoadConnectorsCommand.ExecuteAsync(null),
        "conversations" => editor.LoadHistoryCommand.ExecuteAsync(null),
        "conversation" => editor.LoadConversationCommand.ExecuteAsync(null), _ => throw new ArgumentException(kind)
    };
    private static HttpResponseMessage ReadReply(string kind, AssistantReadRows rows) => kind switch
    {
        "providers" => PresentationJson(rows.Providers, PlatformJsonContext.Default.ProviderCapabilitiesArray),
        "connectors" => PresentationJson(rows.Connectors, PlatformJsonContext.Default.ConnectorInstanceArray),
        "conversations" => PresentationJson(new Page<AssistantConversationDto>(rows.Conversations, null, null), PlatformJsonContext.Default.AssistantConversationPage),
        "conversation" => PresentationJson(new Page<AssistantRunHistoryDto>(rows.History, null, null), PlatformJsonContext.Default.AssistantRunHistoryPage),
        _ => throw new ArgumentException(kind)
    };
    private static INotifyCollectionChanged ReadCollection(ConnectedAssistantViewModel editor, string kind) => kind switch
    {
        "providers" => editor.Providers, "connectors" => editor.Connectors,
        "conversations" => editor.Conversations, "conversation" => editor.History, _ => throw new ArgumentException(kind)
    };
    private static void SeedRead(ConnectedAssistantViewModel editor, string kind, AssistantReadRows rows)
    {
        switch (kind)
        {
            case "providers": editor.Providers.Clear(); foreach (var row in rows.Providers) editor.Providers.Add(row); editor.Provider = rows.Providers[0]; break;
            case "connectors": editor.Connectors.Clear(); foreach (var row in rows.Connectors) editor.Connectors.Add(row); break;
            case "conversations": editor.Conversations.Clear(); foreach (var row in rows.Conversations) editor.Conversations.Add(row); break;
            case "conversation": editor.History.Clear(); foreach (var row in rows.History) editor.History.Add(row); editor.Conversation = rows.Conversations[0]; break;
            default: throw new ArgumentException(kind);
        }
    }
    private static void AssertRead(ConnectedAssistantViewModel editor, string kind, AssistantReadRows rows)
    {
        switch (kind)
        {
            case "providers": Assert.Equal(rows.Providers.Select(x => x.Id), editor.Providers.Select(x => x.Id)); break;
            case "connectors": Assert.Equal(rows.Connectors.Select(x => x.Id), editor.Connectors.Select(x => x.Id)); break;
            case "conversations": Assert.Equal(rows.Conversations.Select(x => x.Id), editor.Conversations.Select(x => x.Id)); break;
            case "conversation": Assert.Equal(rows.History.Select(x => x.Id), editor.History.Select(x => x.Id)); break;
            default: throw new ArgumentException(kind);
        }
    }
    private static async Task SettleReadTasks(Exception? first, Action detach, params Task?[] tasks)
    {
        var failures = new PresentationCleanup(first);
        foreach (var original in tasks)
        {
            if (original is null) continue;
            try { await original; }
            catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.Attempt(detach); failures.ThrowIfFailed();
    }
    private static void RestoreReadPending(ConnectedAssistantViewModel editor, Guid run)
    {
        var draft = editor.CaptureDraft(); draft["run"] = run.ToString(); draft["needsRecovery"] = true;
        editor.RestoreDraft(draft);
    }

    [AvaloniaTheory]
    [InlineData("providers")] [InlineData("connectors")] [InlineData("conversations")] [InlineData("conversation")]
    public async Task AssistantReadPublishesCurrentResponseAndRetainsOriginalTask(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var old = ReadRows("old", session.CurrentProfile!.Id); var received = ReadRows("received", session.CurrentProfile.Id); SeedRead(editor, kind, old);
        var calls = 0; var target = editor.Conversation;
        gateway.Route = (request, _) =>
        {
            calls++; Assert.Equal(HttpMethod.Get, request.Method);
            if (kind == "conversation") Assert.EndsWith($"/{target!.Id:D}/history", request.RequestUri!.AbsolutePath);
            return Task.FromResult(ReadReply(kind, received));
        };
        await ReadAssistant(editor, kind);
        var work = editor.LastReadOperation!; Assert.NotNull(work.ActualFullTask); Assert.True(work.ActualFullTask.IsCompleted);
        Assert.NotNull(work.OriginalRequestTask); Assert.True(work.OriginalRequestTask.IsCompleted); Assert.NotNull(work.ActualReturnedValue);
        Assert.Null(work.BodyFailure); Assert.Equal(1, calls); AssertRead(editor, kind, received); Assert.False(editor.IsBusy);
        if (kind == "providers") Assert.Equal(received.Providers[0].Id, editor.Provider!.Id);
        Assert.Equal(0, gateway.RunRequests); Assert.False(review.IsOpen);
    }

    [AvaloniaFact]
    public async Task AssistantProviderReadRemainsAnonymousEvenWhenPrivateContextIsNotReady()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = new CloudSessionViewModel(new Authorization(clock), Path.Combine(_directory, "anonymous-assistant.json"),
            uri => new HttpClient(gateway) { BaseAddress = uri }, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null);
        // A failed actual context publication leaves the anonymous private-context readiness closed.
        EventHandler failure = (_, _) => throw new InvalidOperationException("Synthetic context observer");
        session.ContextChanged += failure;
        try { await session.SignOutCommand.ExecuteAsync(null); }
        catch (InvalidOperationException) { }
        finally { session.ContextChanged -= failure; }
        Assert.Null(session.Account); Assert.Null(session.CurrentProfile); Assert.False(session.IsContextReady); Assert.False(session.IsChangingContext);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var rows = ReadRows("anonymous", Guid.Empty); var calls = 0;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(ReadReply("providers", rows)); };
        await editor.RefreshAsync(); Assert.Equal(1, calls); AssertRead(editor, "providers", rows); Assert.False(editor.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("providers", false)] [InlineData("providers", true)]
    [InlineData("connectors", false)] [InlineData("connectors", true)]
    [InlineData("conversations", false)] [InlineData("conversations", true)]
    [InlineData("conversation", false)] [InlineData("conversation", true)]
    public async Task AssistantReadStopsAfterResetOrAddSwitchesTheActualProfile(string kind, bool onAdd)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        SeedRead(editor, kind, ReadRows("old", session.CurrentProfile!.Id)); var received = ReadRows("late", session.CurrentProfile.Id);
        var current = ReadRows("new-profile", session.Profiles[1].Id); var changed = false; var calls = 0;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(ReadReply(kind, received)); };
        NotifyCollectionChangedEventHandler observer = (_, args) =>
        {
            if (changed || args.Action != (onAdd ? NotifyCollectionChangedAction.Add : NotifyCollectionChangedAction.Reset)) return;
            changed = true; session.ProfileChoice = session.Profiles[1]; SeedRead(editor, kind, current); editor.Status = "new-profile-status";
        };
        var collection = ReadCollection(editor, kind); collection.CollectionChanged += observer;
        try { await ReadAssistant(editor, kind); }
        finally { collection.CollectionChanged -= observer; }
        Assert.True(changed); AssertRead(editor, kind, current); Assert.Equal("new-profile-status", editor.Status);
        Assert.Equal(1, calls); Assert.False(editor.IsBusy); Assert.NotNull(editor.LastReadOperation!.ActualReturnedValue);
    }

    [AvaloniaTheory]
    [InlineData("providers")] [InlineData("connectors")] [InlineData("conversations")] [InlineData("conversation")]
    public async Task AssistantReadActorAbaWhilePendingRefusesEvenWithoutContextCancellation(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var old = ReadRows("old", session.CurrentProfile!.Id); SeedRead(editor, kind, old); var received = ReadRows("late", session.CurrentProfile.Id);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; };
        var original = ReadAssistant(editor, kind); Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var profile = session.CurrentProfile; var version = session.ContextVersion;
            session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile;
            Assert.Equal(version, session.ContextVersion); editor.Status = "new-actor-status";
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(ReadReply(kind, received)); await SettleReadTasks(first, () => { }, original); }
        AssertRead(editor, kind, old); Assert.Equal("new-actor-status", editor.Status); Assert.False(editor.IsBusy);
        Assert.Same(original, editor.LastReadOperation!.ActualFullTask); Assert.NotNull(editor.LastReadOperation.ActualReturnedValue);
    }

    [AvaloniaTheory]
    [InlineData("providers", false)] [InlineData("providers", true)]
    [InlineData("connectors", false)] [InlineData("connectors", true)]
    [InlineData("conversations", false)] [InlineData("conversations", true)]
    [InlineData("conversation", false)] [InlineData("conversation", true)]
    public async Task AssistantReadBusyChangingOrChangedCannotDispatchForAnotherProfile(string kind, bool changedEvent)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        SeedRead(editor, kind, ReadRows("old", session.CurrentProfile!.Id)); var calls = 0; var switched = false;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(ReadReply(kind, ReadRows("unexpected", session.CurrentProfile!.Id))); };
        void Switch(string? property)
        {
            if (switched || property != nameof(editor.IsBusy) || changedEvent && !editor.IsBusy) return;
            switched = true; session.ProfileChoice = session.Profiles[1]; editor.Status = "new-context-status";
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!changedEvent) Switch(args.PropertyName); };
        PropertyChangedEventHandler changed = (_, args) => { if (changedEvent) Switch(args.PropertyName); };
        editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        try { await ReadAssistant(editor, kind); }
        finally { editor.PropertyChanging -= changing; editor.PropertyChanged -= changed; }
        Assert.True(switched); Assert.Equal(0, calls); Assert.False(editor.IsBusy); Assert.Equal("new-context-status", editor.Status);
        Assert.Null(editor.LastReadOperation!.OriginalRequestTask);
    }

    [AvaloniaTheory]
    [InlineData("pending")] [InlineData("reset")] [InlineData("add")] [InlineData("changing")]
    public async Task AssistantProviderReadPreservesALaterActualChoiceButAllowsItsOwnBindingNullReset(string phase)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var old = ReadRows("old", session.CurrentProfile!.Id); SeedRead(editor, "providers", old); var received = ReadRows("received", session.CurrentProfile.Id);
        var choice = new ProviderCapabilities { Id = "later-choice", Available = true }; var selected = false;
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; };
        void Select() { if (selected) return; selected = true; editor.Provider = choice; editor.Status = "chosen-status"; }
        NotifyCollectionChangedEventHandler collection = (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset) editor.Provider = null;
            if (phase == "reset" && args.Action == NotifyCollectionChangedAction.Reset || phase == "add" && args.Action == NotifyCollectionChangedAction.Add) Select();
        };
        PropertyChangingEventHandler changing = (_, args) => { if (phase == "changing" && args.PropertyName == nameof(editor.Provider)) Select(); };
        editor.Providers.CollectionChanged += collection; editor.PropertyChanging += changing;
        var original = editor.RefreshAsync(); Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (phase == "pending") Select();
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(ReadReply("providers", received));
            await SettleReadTasks(first, () => { editor.Providers.CollectionChanged -= collection; editor.PropertyChanging -= changing; }, original);
        }
        Assert.True(selected); Assert.Same(choice, editor.Provider); Assert.Equal("chosen-status", editor.Status); Assert.False(editor.IsBusy);
    }

    [AvaloniaFact]
    public async Task AssistantProviderNormalItemsResetMayWriteNullAndStillSelectReceivedDefault()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        SeedRead(editor, "providers", ReadRows("old", session.CurrentProfile!.Id)); var rows = ReadRows("received", session.CurrentProfile.Id); var resets = 0;
        gateway.Route = (_, _) => Task.FromResult(ReadReply("providers", rows));
        NotifyCollectionChangedEventHandler binding = (_, args) => { if (args.Action == NotifyCollectionChangedAction.Reset) { resets++; editor.Provider = null; } };
        editor.Providers.CollectionChanged += binding;
        try { await editor.RefreshAsync(); } finally { editor.Providers.CollectionChanged -= binding; }
        Assert.Equal(1, resets); AssertRead(editor, "providers", rows); Assert.Equal(rows.Providers[0].Id, editor.Provider!.Id); Assert.False(editor.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task AssistantConversationTargetAbaCannotRetargetOrPublishOriginalHistory(bool afterSend)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var old = ReadRows("old", session.CurrentProfile!.Id); SeedRead(editor, "conversation", old); var received = ReadRows("late", session.CurrentProfile.Id);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0; var switched = false;
        gateway.Route = (request, _) => { calls++; Assert.EndsWith($"/{old.Conversations[0].Id:D}/history", request.RequestUri!.AbsolutePath); entered.TrySetResult(); return response.Task; };
        void Select() { if (switched) return; switched = true; editor.Conversation = old.Conversations[1]; editor.Conversation = old.Conversations[0]; editor.Status = "selected-again"; }
        PropertyChangedEventHandler busy = (_, args) => { if (!afterSend && args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) Select(); };
        editor.PropertyChanged += busy; var original = ReadAssistant(editor, "conversation"); Exception? first = null;
        try { if (afterSend) { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Select(); } }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(ReadReply("conversation", received)); await SettleReadTasks(first, () => editor.PropertyChanged -= busy, original); }
        Assert.True(switched); Assert.Equal(afterSend ? 1 : 0, calls); AssertRead(editor, "conversation", old);
        Assert.Equal("selected-again", editor.Status); Assert.False(editor.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("pending")] [InlineData("add")] [InlineData("changing")]
    public async Task AssistantHistoryCannotRetireARecoveryDraftInstalledAfterTheOriginalRead(string phase)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var originalRun = Guid.NewGuid(); var newerRun = Guid.NewGuid(); var rows = ReadRows("received", session.CurrentProfile!.Id, originalRun);
        SeedRead(editor, "conversation", rows); RestoreReadPending(editor, originalRun); var installed = false;
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; };
        void Install() { if (installed) return; installed = true; RestoreReadPending(editor, newerRun); }
        NotifyCollectionChangedEventHandler add = (_, args) => { if (phase == "add" && args.Action == NotifyCollectionChangedAction.Add) Install(); };
        PropertyChangingEventHandler changing = (_, args) => { if (phase == "changing" && args.PropertyName == nameof(editor.NeedsRecovery)) Install(); };
        editor.History.CollectionChanged += add; editor.PropertyChanging += changing;
        var original = ReadAssistant(editor, "conversation"); Exception? first = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); if (phase == "pending") Install(); }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(ReadReply("conversation", rows));
            await SettleReadTasks(first, () => { editor.History.CollectionChanged -= add; editor.PropertyChanging -= changing; }, original);
        }
        Assert.True(installed); Assert.True(editor.NeedsRecovery); Assert.Equal(newerRun.ToString(), editor.CaptureDraft()["run"]!.GetValue<string>());
        Assert.Equal(AppText.Get("ui.assistant.recovery.required"), editor.Status);
        Assert.False(editor.IsBusy); Assert.Equal(0, gateway.RunRequests);
    }

    [AvaloniaFact]
    public async Task AssistantHistoryMayRetireOnlyTheUnchangedOriginalTerminalPendingRun()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var pending = Guid.NewGuid(); var rows = ReadRows("terminal", session.CurrentProfile!.Id, pending);
        SeedRead(editor, "conversation", rows); RestoreReadPending(editor, pending); gateway.Route = (_, _) => Task.FromResult(ReadReply("conversation", rows));
        await ReadAssistant(editor, "conversation"); Assert.False(editor.NeedsRecovery);
        Assert.Equal(pending.ToString(), editor.CaptureDraft()["run"]!.GetValue<string>()); Assert.Equal(0, gateway.RunRequests); Assert.False(editor.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("providers", false)] [InlineData("providers", true)]
    [InlineData("conversation", false)] [InlineData("conversation", true)]
    public async Task AssistantReadStatusChangingCannotOverwriteNewContextEvenWhenObserverThrows(string kind, bool throwing)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        SeedRead(editor, kind, ReadRows("old", session.CurrentProfile!.Id)); var rows = ReadRows("received", session.CurrentProfile.Id);
        gateway.Route = (_, _) => Task.FromResult(ReadReply(kind, rows)); var switched = false; var failure = new InvalidOperationException("Original status observer failed");
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (switched || args.PropertyName != nameof(editor.Status)) return;
            switched = true; session.ProfileChoice = session.Profiles[1]; editor.Status = "new-context-status";
            if (throwing) throw failure;
        };
        editor.PropertyChanging += observer;
        try { await ReadAssistant(editor, kind); } finally { editor.PropertyChanging -= observer; }
        Assert.True(switched); Assert.Equal("new-context-status", editor.Status); Assert.False(editor.IsBusy);
        if (throwing) Assert.Same(failure, editor.LastReadOperation!.BodyFailure); else Assert.Null(editor.LastReadOperation!.BodyFailure);
    }

    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task AssistantSubmissionBusyChangingOrChangedCannotSendForAnotherProfile(bool integration, bool changedEvent)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "Original unsent prompt"; editor.IntegrationName = "Original integration";
        var journals = 0; editor.PersistRecoveryAsync = _ => { journals++; return Task.CompletedTask; }; var calls = 0; var switched = false;
        gateway.Route = (_, _) => { calls++; throw new InvalidOperationException("Old submission must not dispatch"); };
        void Switch(string? property)
        {
            if (switched || property != nameof(editor.IsBusy) || changedEvent && !editor.IsBusy) return;
            switched = true; session.ProfileChoice = session.Profiles[1]; editor.Status = "new-context-status";
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!changedEvent) Switch(args.PropertyName); };
        PropertyChangedEventHandler changed = (_, args) => { if (changedEvent) Switch(args.PropertyName); };
        editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        try { await (integration ? editor.CreateIntegrationCommand.ExecuteAsync(null) : editor.RunAssistantCommand.ExecuteAsync(null)); }
        finally { editor.PropertyChanging -= changing; editor.PropertyChanged -= changed; }
        Assert.True(switched); Assert.Equal(0, calls); Assert.Equal(0, journals); Assert.False(editor.IsBusy);
        Assert.Equal("new-context-status", editor.Status); Assert.Null(editor.LastAssistantSubmission!.OriginalSendTask);
        Assert.NotNull(editor.LastAssistantSubmission.ActualFullTask); Assert.True(editor.LastAssistantSubmission.ActualFullTask.IsCompleted);
    }

    [AvaloniaFact]
    public async Task AssistantBusyObserverFailureRetainsFirstAndStillReleasesOwnedBusyAfterCleanupFailure()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var first = new InvalidOperationException("Original Busy changed failure"); var later = new InvalidOperationException("Original Busy cleanup failure"); var calls = 0;
        gateway.Route = (_, _) => { calls++; throw new InvalidOperationException("No dispatch after busy observer fault"); };
        PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) throw first; };
        PropertyChangingEventHandler changing = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) throw later; };
        editor.PropertyChanged += changed; editor.PropertyChanging += changing;
        try
        {
            var original = editor.RefreshAsync(); var error = await Assert.ThrowsAsync<AggregateException>(() => original);
            Assert.Equal(new[] { first, later }, error.Flatten().InnerExceptions); Assert.Same(original, editor.LastReadOperation!.ActualFullTask);
        }
        finally { editor.PropertyChanged -= changed; editor.PropertyChanging -= changing; }
        Assert.False(editor.IsBusy); Assert.Equal(0, calls);
    }

    [AvaloniaFact]
    public async Task AssistantOlderBusyChangingCannotClearANewerSameContextReentrantRead()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var rows = ReadRows("newer", session.CurrentProfile!.Id); var entered = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0; var nested = false; Task? newer = null;
        gateway.Route = (_, _) => { calls++; entered.TrySetResult(); return response.Task; };
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (nested || args.PropertyName != nameof(editor.IsBusy)) return;
            nested = true; newer = editor.RefreshAsync();
        };
        editor.PropertyChanging += changing; var original = editor.RefreshAsync(); Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(original.IsCompleted); Assert.True(editor.IsBusy); Assert.False(newer!.IsCompleted); Assert.Equal(1, calls);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(ReadReply("providers", rows)); await SettleReadTasks(first, () => editor.PropertyChanging -= changing, original, newer); }
        AssertRead(editor, "providers", rows); Assert.False(editor.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task AssistantConversationChangingCannotResumeWithAnOldTargetAfterContextOrDisposal(bool dispose)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var editor = AssistantMemoryEditor(session, review);
        var rows = ReadRows("selected", session.CurrentProfile!.Id); editor.Conversation = rows.Conversations[0]; var changed = false;
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (changed || args.PropertyName != nameof(editor.Conversation)) return;
            changed = true;
            if (dispose) editor.Dispose(); else session.ProfileChoice = session.Profiles[1];
        };
        editor.PropertyChanging += observer;
        try
        {
            editor.Conversation = rows.Conversations[1]; Assert.True(changed); Assert.NotSame(rows.Conversations[1], editor.Conversation);
            editor.Conversation = null; Assert.Null(editor.Conversation);
        }
        finally { editor.PropertyChanging -= observer; editor.Dispose(); }
    }
}
