// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.Collections.Specialized;
using System.ComponentModel;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// SOURCE ONLY: UNRUN_NOT_PARSED_NOT_COMPILED. Actual public commands and existing
// synthetic picker/HTTP/owner receivers; no native picker, network or media decoding.
public sealed partial class CloudSessionTests
{
    public static IEnumerable<object[]> ConnectedUploadCases() => new[] { "media", "caption", "guardian", "proof", "assistant" }
        .Select(name => new object[] { name });
    public static IEnumerable<object[]> ConnectedUploadBusyCases() => ConnectedUploadCases()
        .SelectMany(row => new[] { new object[] { row[0], false }, new object[] { row[0], true } });

    public static IEnumerable<object[]> ConnectedUploadReturnCases() => new[]
    {
        new object[] { "media", false }, new object[] { "caption", false }, new object[] { "assistant", false },
        new object[] { "guardian", false }, new object[] { "guardian", true }, new object[] { "proof", false }, new object[] { "proof", true }
    };

    private sealed class UploadPublicationCase(ConnectedFeatureViewModel feature,
        Workspace.SelectedStorageInputLifetimeTests.InputFiles files,
        Workspace.SelectedStorageInputLifetimeTests.InputStream stream,
        Workspace.SelectedStorageInputLifetimeTests.InputOwner owner, MediaDto media, CaptionDto caption) : IDisposable
    {
        internal ConnectedFeatureViewModel Feature { get; } = feature;
        internal Workspace.SelectedStorageInputLifetimeTests.InputFiles Files { get; } = files;
        internal Workspace.SelectedStorageInputLifetimeTests.InputStream Stream { get; } = stream;
        internal Workspace.SelectedStorageInputLifetimeTests.InputOwner Owner { get; } = owner;
        internal MediaDto Media { get; } = media;
        internal CaptionDto Caption { get; } = caption;
        internal required string Name { get; init; }
        internal Task Run() => SelectedCommand(Name, Feature);
        internal SelectedStorageInputUse? Work => SelectedWork(Feature);
        internal HttpResponseMessage Reply() => Name == "caption"
            ? PresentationJson(Caption, PlatformJsonContext.Default.CaptionDto)
            : PresentationJson(Media, PlatformJsonContext.Default.MediaDto);
        internal string[] Values() => Feature switch
        {
            DocumentsViewModel value when Name == "caption" => value.UploadedMedia.SelectMany(row => row.Captions).Select(row => row.Id.ToString()).ToArray(),
            DocumentsViewModel value => value.UploadedMedia.Select(row => row.Id.ToString()).ToArray(),
            PeopleViewModel value => value.EvidenceMedia is null ? [] : [value.EvidenceMedia.Id.ToString()],
            DiscoveryViewModel value => value.UploadedProof is null ? [] : [value.UploadedProof.Id.ToString()],
            ConnectedAssistantViewModel value => value.Attachments.Select(row => row.Id.ToString()).ToArray(),
            _ => throw new InvalidOperationException()
        };
        internal void LaterRawInput()
        {
            switch (Feature)
            {
                case DocumentsViewModel value: value.Title = "Later unfinished title"; break;
                case PeopleViewModel value: value.Bio = "Later unfinished biography"; break;
                case DiscoveryViewModel value: value.Name = "Later unfinished listing"; break;
                case ConnectedAssistantViewModel value: value.Prompt = "Later unfinished prompt"; break;
            }
        }
        internal void AssertLaterRawInput()
        {
            switch (Feature)
            {
                case DocumentsViewModel value: Assert.Equal("Later unfinished title", value.Title); break;
                case PeopleViewModel value: Assert.Equal("Later unfinished biography", value.Bio); break;
                case DiscoveryViewModel value: Assert.Equal("Later unfinished listing", value.Name); break;
                case ConnectedAssistantViewModel value: Assert.Equal("Later unfinished prompt", value.Prompt); break;
            }
        }
        internal void RetireTarget()
        {
            switch (Feature)
            {
                case DocumentsViewModel value when Name == "caption":
                    var media = value.CaptionMedia; value.CaptionMedia = Media with { Id = Guid.NewGuid() }; value.CaptionMedia = media; break;
                case DocumentsViewModel value: value.DiscardDraftCommand.Execute(null); break;
                case PeopleViewModel value:
                    var evidence = value.EvidenceMedia; value.EvidenceMedia = Media with { Id = Guid.NewGuid() }; value.EvidenceMedia = evidence; break;
                case DiscoveryViewModel value:
                    var proof = value.UploadedProof; value.UploadedProof = Media with { Id = Guid.NewGuid() }; value.UploadedProof = proof; break;
                case ConnectedAssistantViewModel value:
                    var provider = value.Provider; value.Provider = provider! with { Id = "later-provider" }; value.Provider = provider; break;
            }
        }
        internal IDisposable ObserveReturned(Action observer, bool changing = false)
        {
            if (Feature is DocumentsViewModel document && Name == "media")
            {
                NotifyCollectionChangedEventHandler handler = (_, args) => { if (args.Action == NotifyCollectionChangedAction.Add) observer(); };
                document.UploadedMedia.CollectionChanged += handler;
                return new UploadObserver(() => document.UploadedMedia.CollectionChanged -= handler);
            }
            if (Feature is ConnectedAssistantViewModel assistant)
            {
                NotifyCollectionChangedEventHandler handler = (_, args) => { if (args.Action == NotifyCollectionChangedAction.Add) observer(); };
                assistant.Attachments.CollectionChanged += handler;
                return new UploadObserver(() => assistant.Attachments.CollectionChanged -= handler);
            }
            if (Feature is DocumentsViewModel captionEditor)
            {
                NotifyCollectionChangedEventHandler handler = (_, args) => { if (args.Action == NotifyCollectionChangedAction.Replace) observer(); };
                captionEditor.UploadedMedia.CollectionChanged += handler;
                return new UploadObserver(() => captionEditor.UploadedMedia.CollectionChanged -= handler);
            }
            var name = Feature is PeopleViewModel ? nameof(PeopleViewModel.EvidenceMedia) : nameof(DiscoveryViewModel.UploadedProof);
            if (changing)
            {
                PropertyChangingEventHandler handler = (_, args) => { if (args.PropertyName == name) observer(); };
                Feature.PropertyChanging += handler; return new UploadObserver(() => Feature.PropertyChanging -= handler);
            }
            PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName == name) observer(); };
            Feature.PropertyChanged += changed; return new UploadObserver(() => Feature.PropertyChanged -= changed);
        }
        public void Dispose() => Feature.Dispose();
    }
    private sealed class UploadObserver(Action detach) : IDisposable { public void Dispose() => detach(); }
    private async Task<UploadPublicationCase> UploadPublication(string name, CloudSessionViewModel session, ActionReviewViewModel review, Gateway gateway,
        Exception? streamFailure = null, Exception? ownerFailure = null, Task? close = null, Action? onClose = null)
    {
        var events = new List<string>();
        var stream = new Workspace.SelectedStorageInputLifetimeTests.InputStream(events) { CloseFailure = streamFailure, CloseTask = close, OnClose = onClose };
        var owner = new Workspace.SelectedStorageInputLifetimeTests.InputOwner(events) { Failure = ownerFailure };
        var files = new Workspace.SelectedStorageInputLifetimeTests.InputFiles(new(name == "caption" ? "private.vtt" : "private.png", "application/octet-stream", stream, owner));
        var media = new MediaDto { Id = Guid.NewGuid(), Revision = 7, ContentType = "video/mp4", FileName = "synthetic returned media" };
        var caption = new CaptionDto("en", "human", "https://gateway.example/caption", null) { Id = Guid.NewGuid(), SourceRevision = 7 };
        var feature = SelectedConsumer(name, session, review, files);
        if (feature is DocumentsViewModel document && name == "caption") { document.UploadedMedia.Add(media); document.CaptionMedia = media; document.CaptionLanguage = "en"; }
        await ReviewUploadForFixtureAsync(feature,gateway);
        return new(feature, files, stream, owner, media, caption) { Name = name };
    }
    private static void RouteUpload(Gateway gateway, UploadPublicationCase probe, Func<Task<HttpResponseMessage>> response,
        Action entered, Action<HttpRequestMessage>? sent = null)
    {
        gateway.Route = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.EndsWith("/status", StringComparison.Ordinal))
                return Task.FromResult(PresentationJson(probe.Media, PlatformJsonContext.Default.MediaDto));
            if (request.Method == HttpMethod.Post && (path.EndsWith("/media", StringComparison.Ordinal) || path.EndsWith("/captions", StringComparison.Ordinal)))
            { sent?.Invoke(request); entered(); return response(); }
            return null;
        };
    }
    private static async Task SettleUploadTasks(Exception? first, Exception? observed, Action detach, params Task?[] tasks)
    {
        var failures = new PresentationCleanup(first);
        foreach (var task in tasks)
        {
            if (task is null) continue;
            try { await task; }
            catch (Exception error) when (ReferenceEquals(error, observed)) { }
            catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.Attempt(detach); failures.ThrowIfFailed();
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedUploadCases))]
    public async Task ConnectedUploadCurrentReturnPreservesLaterUnrelatedRawInputAndActualSelectedTasks(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication(name, session, review, http);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = probe.Reply(); var calls = 0; RouteUpload(http, probe, () => response.Task, () => { calls++; entered.TrySetResult(); });
        var original = probe.Run(); Exception? first = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); probe.LaterRawInput(); }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleUploadTasks(first, null, () => { }, original); }
        var work = probe.Work!; Assert.Single(probe.Values()); probe.AssertLaterRawInput(); Assert.Equal(1, calls);
        Assert.Same(probe.Files.PickerTask, work.PickerTask); Assert.True(work.BodyTask!.IsCompletedSuccessfully); Assert.True(work.UseTask!.IsCompletedSuccessfully);
        Assert.Same(probe.Files.Selected, work.SelectedReceiver); Assert.True(work.CloseAttempted); Assert.True(work.CloseReturned);
        if (name == "caption") Assert.Same(await Assert.IsAssignableFrom<Task<CaptionDto>>(work.RequestTask), work.ActualReturnedValue);
        else Assert.Same(await Assert.IsAssignableFrom<Task<MediaDto>>(work.RequestTask), work.ActualReturnedValue);
        Assert.Equal(1, probe.Stream.AsyncCloses); Assert.Equal(1, probe.Owner.Closes); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedUploadBusyCases))]
    public async Task ConnectedUploadBusyCallbackActorAbaNeverStartsPickerOrTransport(string name, bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication(name, session, review, http);
        var fired = false; var calls = 0;
        void Switch() { if (fired) return; fired = true; var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; probe.Feature.Status = "New actor warning"; }
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(probe.Feature.IsBusy)) Switch(); };
        PropertyChangedEventHandler published = (_, args) => { if (changed && args.PropertyName == nameof(probe.Feature.IsBusy) && probe.Feature.IsBusy) Switch(); };
        probe.Feature.PropertyChanging += changing; probe.Feature.PropertyChanged += published;
        RouteUpload(http, probe, () => Task.FromResult(probe.Reply()), () => calls++);
        try { await probe.Run(); }
        finally { probe.Feature.PropertyChanging -= changing; probe.Feature.PropertyChanged -= published; }
        Assert.True(fired); Assert.Equal(0, probe.Files.Picks); Assert.Equal(0, calls); Assert.Null(probe.Work);
        Assert.Equal("New actor warning", probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedUploadBusyCases))]
    public async Task ConnectedUploadPendingResponseCannotPublishIntoLaterActorOrDisposedView(string name, bool dispose)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication(name, session, review, http);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = probe.Reply(); var calls = 0; RouteUpload(http, probe, () => response.Task, () => { calls++; entered.TrySetResult(); });
        var original = probe.Run(); Exception? first = null; string[]? before = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (dispose) probe.Dispose(); else { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            before = probe.Values(); probe.Feature.Status = "Later view warning";
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleUploadTasks(first, null, () => { }, original); }
        Assert.Equal(before, probe.Values()); Assert.Equal("Later view warning", probe.Feature.Status); Assert.Equal(1, calls);
        // A cancelled client may never return/deserialise the server response. Only a
        // normally completed original request supplies a known returned DTO.
        var work = probe.Work!;
        if (work.RequestTask is Task<MediaDto> media && media.IsCompletedSuccessfully) Assert.Same(await media, work.ActualReturnedValue);
        else if (work.RequestTask is Task<CaptionDto> caption && caption.IsCompletedSuccessfully) Assert.Same(await caption, work.ActualReturnedValue);
        else Assert.Null(work.ActualReturnedValue);
        Assert.Equal(1, probe.Stream.AsyncCloses); Assert.Equal(1, probe.Owner.Closes);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedUploadCases))]
    public async Task ConnectedUploadLaterTargetAbaOrDiscardRetiresOnlyTheOldReturn(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication(name, session, review, http);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = probe.Reply(); RouteUpload(http, probe, () => response.Task, () => entered.TrySetResult());
        var original = probe.Run(); Exception? first = null; string[]? before = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); probe.RetireTarget(); before = probe.Values(); probe.Feature.Status = "Later target warning"; }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleUploadTasks(first, null, () => { }, original); }
        Assert.Equal(before, probe.Values()); Assert.Equal("Later target warning", probe.Feature.Status); Assert.NotNull(probe.Work!.ActualReturnedValue);
        Assert.Equal(1, probe.Files.Picks); Assert.Equal(1, probe.Owner.Closes); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedUploadCases))]
    public async Task ConnectedUploadCapturesOriginalTargetBeforeBusyChangedCanRetargetIt(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication(name, session, review, http);
        var fired = false; var calls = 0;
        PropertyChangedEventHandler busy = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(probe.Feature.IsBusy) || !probe.Feature.IsBusy) return;
            fired = true; probe.RetireTarget(); probe.Feature.Status = "Later clicked target";
        };
        probe.Feature.PropertyChanged += busy; RouteUpload(http, probe, () => Task.FromResult(probe.Reply()), () => calls++);
        try { await probe.Run(); } finally { probe.Feature.PropertyChanged -= busy; }
        Assert.True(fired); Assert.Equal(0, calls); Assert.Equal(0, probe.Files.Picks); Assert.Null(probe.Work);
        Assert.Equal("Later clicked target", probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedUploadReturnCases))]
    public async Task ConnectedUploadReturnedScalarReplaceOrAddCannotContinueAfterBorrowedClear(string name, bool changing)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication(name, session, review, http);
        var fired = false;
        using var observer = probe.ObserveReturned(() => { if (fired) return; fired = true; probe.Feature.ClearPrivateContext(); probe.Feature.Status = "Cleared view warning"; }, changing);
        RouteUpload(http, probe, () => Task.FromResult(probe.Reply()), () => { });
        await probe.Run(); Assert.True(fired); Assert.Empty(probe.Values()); Assert.Equal("Cleared view warning", probe.Feature.Status);
        if (probe.Feature is DocumentsViewModel document && name == "caption") Assert.Null(document.CaptionMedia);
        Assert.NotNull(probe.Work!.ActualReturnedValue); Assert.Equal(1, probe.Stream.AsyncCloses); Assert.Equal(1, probe.Owner.Closes);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedUploadCases))]
    public async Task ConnectedUploadStatusChangingCannotOverwriteANewerViewWarning(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication(name, session, review, http); var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        { if (fired || args.PropertyName != nameof(probe.Feature.Status)) return; fired = true; probe.Feature.ClearPrivateContext(); probe.Feature.Status = "New status owner"; };
        probe.Feature.PropertyChanging += changing; RouteUpload(http, probe, () => Task.FromResult(probe.Reply()), () => { });
        try { await probe.Run(); } finally { probe.Feature.PropertyChanging -= changing; }
        Assert.True(fired); Assert.Equal("New status owner", probe.Feature.Status); Assert.Empty(probe.Values()); Assert.NotNull(probe.Work!.ActualReturnedValue);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedUploadCases))]
    public async Task ConnectedUploadReturnedObserverFirstSurvivesBothOriginalCleanupFailuresWithoutResend(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        var first = new IOException("actual returned publication"); var stream = new IOException("original stream release"); var owner = new IOException("original owner release");
        using var probe = await UploadPublication(name, session, review, http, stream, owner); var calls = 0;
        using var observer = probe.ObserveReturned(() => throw first);
        RouteUpload(http, probe, () => Task.FromResult(probe.Reply()), () => calls++);
        var original = probe.Run(); var failure = await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(() => original);
        var work = probe.Work!; Assert.Same(first, work.FirstFailure); Assert.Same(first, failure.BodyFailure); Assert.Same(failure, work.OutcomeFailure);
        Assert.Same(stream, failure.CleanupFailures[0]); Assert.Same(owner, failure.CleanupFailures[1]);
        Assert.Same(first, failure.InnerExceptions[0]); Assert.Same(stream, failure.InnerExceptions[1]); Assert.Same(owner, failure.InnerExceptions[2]);
        Assert.NotNull(work.ActualReturnedValue); Assert.Equal(1, calls); Assert.Equal(1, probe.Files.Picks); Assert.Equal(1, probe.Stream.AsyncCloses); Assert.Equal(1, probe.Owner.Closes);
        Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedUploadCases))]
    public async Task ConnectedUploadKnownReturnWaitsOriginalCloseAndRetainsExactSettledCleanupCarrier(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); var entered = PresentationSignal(); var release = PresentationSignal(); var cleanup = new IOException("held original close");
        using var probe = await UploadPublication(name, session, review, http, close: release.Task, onClose: () => entered.TrySetResult());
        var calls = 0; RouteUpload(http, probe, () => Task.FromResult(probe.Reply()), () => calls++);
        var original = probe.Run(); Task? refused = null; Exception? first = null; Exception? observed = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(original.IsCompleted); Assert.False(probe.Work!.UseTask!.IsCompleted); Assert.True(probe.Work.BodyTask!.IsCompletedSuccessfully);
            Assert.NotNull(probe.Work.ActualReturnedValue); Assert.Equal(0, probe.Owner.Closes); Assert.Single(probe.Values());
            release.TrySetException(cleanup); observed = await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(() => original);
            Assert.Same(probe.Work.OutcomeFailure, observed); Assert.Same(cleanup, probe.Work.FirstFailure); Assert.True(probe.Work.CloseAttempted); Assert.False(probe.Work.CloseReturned);
            var retained = probe.Work; refused = probe.Run();
            Assert.Same(observed, await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(() => refused!));
            Assert.Same(retained, probe.Work); Assert.Equal(1, probe.Files.Picks); Assert.Equal(1, calls);
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetException(cleanup); await SettleUploadTasks(first, observed, () => { }, original, refused); }
        Assert.Equal(1, calls); Assert.Equal(1, probe.Owner.Closes); Assert.Equal(1, probe.Stream.AsyncCloses);
        Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), probe.Feature.Status);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedUploadKnownStatusObserverFirstPrecedesBusyRetirementFailure(bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication("proof", session, review, http);
        var first = new IOException("returned status observer"); var later = new IOException("busy retirement observer");
        var fired = false; var retirement = false;
        void StatusFault() { if (fired) return; fired = true; throw first; }
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (!changed && args.PropertyName == nameof(probe.Feature.Status)) StatusFault();
            if (!retirement && fired && args.PropertyName == nameof(probe.Feature.IsBusy) && probe.Feature.IsBusy)
            { retirement = true; throw later; }
        };
        PropertyChangedEventHandler published = (_, args) => { if (changed && args.PropertyName == nameof(probe.Feature.Status)) StatusFault(); };
        probe.Feature.PropertyChanging += changing; probe.Feature.PropertyChanged += published;
        RouteUpload(http, probe, () => Task.FromResult(probe.Reply()), () => { });
        try
        {
            var original = probe.Run(); var failure = await Assert.ThrowsAsync<AggregateException>(() => original);
            Assert.Same(first, failure.InnerExceptions[0]); Assert.Same(later, failure.InnerExceptions[1]);
            Assert.Same(first, probe.Work!.FirstFailure); Assert.Same(first, probe.Work.OutcomeFailure);
            Assert.NotNull(probe.Work.ActualReturnedValue); Assert.Single(probe.Values());
            Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
        }
        finally { probe.Feature.PropertyChanging -= changing; probe.Feature.PropertyChanged -= published; }
        Assert.True(fired); Assert.True(retirement); Assert.Equal(1, probe.Stream.AsyncCloses); Assert.Equal(1, probe.Owner.Closes);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task CaptionOriginalStatusReadCannotDispatchAfterMediaOrLanguageAba(bool language)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication("caption", session, review, http);
        var vm = (DocumentsViewModel)probe.Feature; var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = PresentationJson(probe.Media, PlatformJsonContext.Default.MediaDto); var posts = 0;
        http.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/status", StringComparison.Ordinal)) { entered.TrySetResult(); return response.Task; }
            if (request.Method == HttpMethod.Post) { posts++; return Task.FromResult(probe.Reply()); }
            return null;
        };
        var original = probe.Run(); Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (language) { vm.CaptionLanguage = "fr"; vm.CaptionLanguage = "en"; } else probe.RetireTarget();
            vm.Status = "New caption intent";
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleUploadTasks(first, null, () => { }, original); }
        Assert.Equal(0, posts); Assert.Null(probe.Work!.RequestTask); Assert.NotNull(probe.Work.ReadTask); Assert.Null(probe.Work.ActualReturnedValue);
        Assert.Same(probe.Media, vm.CaptionMedia); Assert.Empty(vm.CaptionMedia!.Captions); Assert.Equal("New caption intent", vm.Status); Assert.Equal(1, probe.Owner.Closes);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task CaptionSelectedValueCallbacksPreserveLaterSameIdChoiceAndStopOldStatus(bool changed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication("caption", session, review, http);
        var vm = (DocumentsViewModel)probe.Feature; var later = probe.Media with { Revision = 9 }; var fired = false;
        void Select() { if (fired) return; fired = true; vm.CaptionMedia = later; vm.Status = "Later same-id media"; }
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(vm.CaptionMedia)) Select(); };
        PropertyChangedEventHandler published = (_, args) => { if (changed && args.PropertyName == nameof(vm.CaptionMedia)) Select(); };
        vm.PropertyChanging += changing; vm.PropertyChanged += published; RouteUpload(http, probe, () => Task.FromResult(probe.Reply()), () => { });
        try { await probe.Run(); } finally { vm.PropertyChanging -= changing; vm.PropertyChanged -= published; }
        Assert.True(fired); Assert.Same(later, vm.CaptionMedia); Assert.Equal("Later same-id media", vm.Status);
        Assert.Equal(probe.Caption.Id, Assert.Single(Assert.Single(vm.UploadedMedia).Captions).Id); Assert.NotNull(probe.Work!.ActualReturnedValue);
    }

    [AvaloniaFact]
    public async Task CaptionPostUsesOriginalClickedLanguageAndRevisionAndLaterLanguageKeepsItsOwnWarning()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication("caption", session, review, http);
        var vm = (DocumentsViewModel)probe.Feature; var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = probe.Reply(); var calls = 0;
        RouteUpload(http, probe, () => response.Task, () => { calls++; entered.TrySetResult(); }, request =>
        {
            Assert.EndsWith($"/{probe.Media.Id:D}/captions", request.RequestUri!.AbsolutePath);
            Assert.Contains("language=en", request.RequestUri.Query); Assert.Contains("sourceRevision=7", request.RequestUri.Query);
        });
        var original = probe.Run(); Exception? first = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); vm.CaptionLanguage = "fr"; vm.Status = "Later French caption intent"; }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleUploadTasks(first, null, () => { }, original); }
        Assert.Equal(1, calls); Assert.Equal("fr", vm.CaptionLanguage); Assert.Equal("Later French caption intent", vm.Status);
        Assert.Same(probe.Media, vm.CaptionMedia); Assert.Empty(vm.CaptionMedia!.Captions); Assert.NotNull(probe.Work!.ActualReturnedValue);
    }

    [AvaloniaFact]
    public async Task CaptionRefusesAStatusDtoForDifferentMediaBeforeAnyCaptionPost()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication("caption", session, review, http);
        var vm = (DocumentsViewModel)probe.Feature; var posts = 0;
        http.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/status", StringComparison.Ordinal))
            { Assert.EndsWith($"/{probe.Media.Id:D}/status", request.RequestUri.AbsolutePath); return Task.FromResult(PresentationJson(probe.Media with { Id = Guid.NewGuid() }, PlatformJsonContext.Default.MediaDto)); }
            if (request.Method == HttpMethod.Post) { posts++; return Task.FromResult(probe.Reply()); }
            return null;
        };
        await probe.Run(); Assert.Equal(0, posts); Assert.Null(probe.Work!.ActualReturnedValue); Assert.IsType<InvalidDataException>(probe.Work.FirstFailure);
        Assert.Same(probe.Media, vm.CaptionMedia); Assert.Empty(vm.CaptionMedia!.Captions); Assert.Equal(1, probe.Owner.Closes);
    }

    [AvaloniaTheory, MemberData(nameof(ConnectedUploadCases))]
    public async Task ConnectedUploadTransportFailureBeforeReturnKeepsExistingUnknownOutcomePolicyAndDoesNotRetry(string name)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication(name, session, review, http);
        var originalFailure = new IOException("transport did not return"); var calls = 0;
        RouteUpload(http, probe, () => Task.FromException<HttpResponseMessage>(originalFailure), () => calls++);
        await probe.Run(); Assert.Same(originalFailure, probe.Work!.FirstFailure); Assert.Null(probe.Work.ActualReturnedValue); Assert.Empty(probe.Values());
        Assert.Equal(1, calls); Assert.Equal(1, probe.Files.Picks); Assert.Equal(1, probe.Owner.Closes);
        Assert.Equal(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), probe.Feature.Status);
    }

    [AvaloniaTheory]
    [InlineData("media-correction", false)] [InlineData("media-correction", true)]
    [InlineData("caption-correction", false)] [InlineData("caption-correction", true)]
    [InlineData("caption-missing", false)] [InlineData("caption-missing", true)]
    [InlineData("assistant-ineligible", false)] [InlineData("assistant-ineligible", true)]
    public async Task ConnectedUploadPriorCleanResultCannotSupplyANewPreflightFailureStatus(string refusal, bool changed)
    {
        var name = refusal.StartsWith("caption", StringComparison.Ordinal) ? "caption"
            : refusal.StartsWith("assistant", StringComparison.Ordinal) ? "assistant" : "media";
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var probe = await UploadPublication(name, session, review, http);
        var calls = 0; RouteUpload(http, probe, () => Task.FromResult(probe.Reply()), () => calls++);
        var successful = probe.Run(); await successful;
        var retained = probe.Work!; Assert.NotNull(retained.ActualReturnedValue); Assert.True(retained.UseTask!.IsCompletedSuccessfully);
        Assert.True(retained.CloseReturned); Assert.False(retained.HasUnknownCleanup); Assert.Equal(1, calls); Assert.Equal(1, probe.Files.Picks);
        if (probe.Feature is DocumentsViewModel document)
        {
            if (refusal == "caption-missing") document.CaptionMedia = null;
            else document.IsCorrection = true;
        }
        else ((ConnectedAssistantViewModel)probe.Feature).Provider = new() { Id = "ineligible", Available = false, SupportsImages = false };
        probe.Feature.Status = "New invocation preflight";
        var observerFailure = new IOException("new preflight status observer"); var fired = false;
        void FailOnce() { if (fired) return; fired = true; throw observerFailure; }
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(probe.Feature.Status)) FailOnce(); };
        PropertyChangedEventHandler published = (_, args) => { if (changed && args.PropertyName == nameof(probe.Feature.Status)) FailOnce(); };
        probe.Feature.PropertyChanging += changing; probe.Feature.PropertyChanged += published;
        try
        {
            var refused = probe.Run(); Assert.Same(observerFailure, await Assert.ThrowsAsync<IOException>(() => refused));
        }
        finally { probe.Feature.PropertyChanging -= changing; probe.Feature.PropertyChanged -= published; }
        Assert.True(fired); Assert.Same(retained, probe.Work); Assert.True(retained.UseTask!.IsCompletedSuccessfully);
        Assert.Equal(1, calls); Assert.Equal(1, probe.Files.Picks); Assert.Equal(1, probe.Stream.AsyncCloses); Assert.Equal(1, probe.Owner.Closes);
        Assert.Equal(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), probe.Feature.Status);
        Assert.NotEqual(AppText.Get("ui.operation.response.received.presentation.failed"), probe.Feature.Status); Assert.False(probe.Feature.IsBusy);
    }
}
