// SPDX-License-Identifier: MPL-2.0
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Managed public-command cases with the existing synthetic HTTP handler only.
// UNRUN_NOT_PARSED_NOT_COMPILED. No actual service effect or durable recovery is proved.
public sealed partial class CloudSessionTests
{
    private sealed class PostReturnCase(ConnectedFeatureViewModel feature) : IDisposable
    {
        internal ConnectedFeatureViewModel Feature { get; } = feature;
        internal required Func<Task> Submit { get; init; }
        internal required Func<HttpResponseMessage> Reply { get; init; }
        internal required Func<string[]> Values { get; init; }
        internal required Func<string[]> ReturnedValues { get; init; }
        internal required Func<Task?> Original { get; init; }
        internal required Func<Task?> Post { get; init; }
        internal required Func<bool> Returned { get; init; }
        internal required Func<bool> Retired { get; init; }
        internal required Func<bool> PresentationFailed { get; init; }
        internal required Func<Exception?> RequestFailure { get; init; }
        internal required Func<Exception?> PresentationError { get; init; }
        internal required Action InputAba { get; init; }
        internal required Action SeedLater { get; init; }
        internal required string Path { get; init; }
        internal required string[] Expected { get; init; }
        public void Dispose() => Feature.Dispose();
    }
    private static readonly DateTimeOffset PostReturnTime = new(2026, 10, 17, 8, 0, 0, TimeSpan.Zero);
    private static WeatherForecastDto PostForecast(string label) => new(12.346, 77.123, 12.3, 77.1,
        PostReturnTime, "UTC", "model-derived", label, "Synthetic licence", "https://weather.example/",
        [new("2026-10-17", 20, 30, 1, 2)]);
    private static IngestionProposalDto PostProposal(Guid id, string label) => new(id, "fixture", label, "1", new('a', 64),
        "pending", 1, PostReturnTime, new() { Kind = "knowledge", Title = label, Language = "en" }, null, []);
    private static PostReturnCase PostCase(string name, CloudSessionViewModel session)
    {
        if (name == "weather")
        {
            var vm = new WeatherViewModel(session) { Latitude = "12.34567", Longitude = "77.12345", Days = 3, DisclosureAccepted = true,
                Availability = new(true, "configured", "Synthetic reviewed weather", new("https://weather.example", "self-hosted", new('a', 64))) };
            return new(vm)
            {
                Submit = () => vm.RequestForecastCommand.ExecuteAsync(null), Path = "/api/v1/app-services/weather/forecast",
                Reply = () => PresentationJson(PostForecast("returned"), PlatformJsonContext.Default.WeatherForecastDto),
                Values = () => vm.Forecast is { } value ? [value.Attribution] : [],
                ReturnedValues = () => vm.LastForecastRequest?.ActualReturnedValue is { } value ? [value.Attribution] : [],
                Original = () => vm.LastForecastRequest?.OriginalRequestTask, Post = () => vm.LastForecastRequest?.ActualPostTask,
                Returned = () => vm.LastForecastRequest?.ResponseReturned == true, Retired = () => vm.LastForecastRequest?.PublicationRetired == true,
                PresentationFailed = () => vm.LastForecastRequest?.PublicationFailed == true,
                RequestFailure = () => vm.LastForecastRequest?.RequestFailure,
                PresentationError = () => vm.LastForecastRequest?.PresentationFailure,
                InputAba = () => { var old = vm.Latitude; vm.Latitude = "14"; vm.Latitude = old; },
                SeedLater = () => vm.Forecast = PostForecast("later"), Expected = ["returned"]
            };
        }
        if (name != "ingestion") throw new ArgumentException(name);
        var ingestion = new IngestionReviewViewModel(session);
        PrepareEditorialQuery(ingestion); // Current actual row + recipient review; original return/currentness assertions remain.
        var first = PostProposal(Guid.NewGuid(), "returned-one"); var second = PostProposal(Guid.NewGuid(), "returned-two");
        return new(ingestion)
        {
            Submit = () => ingestion.FetchCommand.ExecuteAsync(null), Path = "/api/v1/content/ingestion/fetch",
            Reply = () => PresentationJson(new[] { first, second }, PlatformJsonContext.Default.IngestionProposalDtoArray),
            Values = () => ingestion.Proposals.Select(x => x.Identifier).ToArray(),
            ReturnedValues = () => ingestion.LastFetchRequest?.ActualReturnedValue?.Select(x => x.Identifier).ToArray() ?? [],
            Original = () => ingestion.LastFetchRequest?.OriginalRequestTask, Post = () => ingestion.LastFetchRequest?.ActualPostTask,
            Returned = () => ingestion.LastFetchRequest?.ResponseReturned == true, Retired = () => ingestion.LastFetchRequest?.PublicationRetired == true,
            PresentationFailed = () => ingestion.LastFetchRequest?.PublicationFailed == true,
            RequestFailure = () => ingestion.LastFetchRequest?.RequestFailure,
            PresentationError = () => ingestion.LastFetchRequest?.PresentationFailure,
            InputAba = () => { var old = ingestion.Query; ingestion.Query = "later query"; ingestion.Query = old; },
            SeedLater = () => ingestion.Proposals.Add(PostProposal(Guid.NewGuid(), "later")), Expected = ["returned-one", "returned-two"]
        };
    }
    // Every original response is released by the caller before this helper joins the actual request.
    // An already-observed expected failure is not thrown a second time; all other failures retain FIRST.
    private static async Task SettlePostReturn(Exception? first, Action detach, Task? original, Exception? observed = null)
    {
        var failures = new PresentationCleanup(first);
        if (original is not null)
            try { await original; }
            catch (Exception error) when (ReferenceEquals(error, observed)) { }
            catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        failures.Attempt(detach); failures.ThrowIfFailed();
    }

    [Theory]
    [InlineData("weather")] [InlineData("ingestion")]
    public async Task PostReturnCurrentCommandUsesExactCapturedPayloadAndRetainsItsActualReturn(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase(name, session); var calls = 0; string? payload = null;
        gateway.Route = async (request, ct) =>
        {
            calls++; Assert.Equal(HttpMethod.Post, request.Method); Assert.Equal(f.Path, request.RequestUri!.AbsolutePath);
            payload = await request.Content!.ReadAsStringAsync(ct); return f.Reply();
        };
        var original = f.Submit(); await original;
        Assert.Same(original, f.Original()); Assert.True(f.Post()!.IsCompletedSuccessfully); Assert.True(f.Returned());
        Assert.False(f.Retired()); Assert.False(f.PresentationFailed()); Assert.Null(f.RequestFailure());
        Assert.Equal(f.Expected, f.Values()); Assert.Equal(f.Expected, f.ReturnedValues()); Assert.False(f.Feature.IsBusy); Assert.Equal(1, calls);
        using var json = JsonDocument.Parse(payload!); var root = json.RootElement;
        if (name == "weather")
        {
            Assert.Equal(12.346, root.GetProperty("latitude").GetDouble()); Assert.Equal(77.123, root.GetProperty("longitude").GetDouble());
            Assert.Equal(3, root.GetProperty("days").GetInt32()); Assert.True(root.GetProperty("locationDisclosureAccepted").GetBoolean());
        }
        else { Assert.Equal("crossref", root.GetProperty("source").GetString()); Assert.Equal("https://editorial.invalid", root.GetProperty("reviewedRecipient").GetProperty("origin").GetString()); Assert.Equal("original query", root.GetProperty("query").GetString()); }
    }

    [Theory]
    [InlineData("latitude", false)] [InlineData("latitude", true)] [InlineData("longitude", false)] [InlineData("longitude", true)]
    [InlineData("days", false)] [InlineData("days", true)] [InlineData("disclosure", false)] [InlineData("disclosure", true)]
    [InlineData("query", false)] [InlineData("query", true)] [InlineData("source", false)] [InlineData("source", true)]
    public async Task PostReturnBusyCallbacksCannotRetargetOrReuseAnAbaInput(string operand, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase(operand is "query" or "source" ? "ingestion" : "weather", session); var fired = false; var calls = 0;
        void Edit()
        {
            if (fired) return; fired = true;
            if (f.Feature is WeatherViewModel weather)
                switch (operand)
                {
                    case "latitude": weather.Latitude = "14"; weather.Latitude = "12.34567"; break;
                    case "longitude": weather.Longitude = "78"; weather.Longitude = "77.12345"; break;
                    case "days": weather.Days = 4; weather.Days = 3; break;
                    case "disclosure": weather.DisclosureAccepted = false; weather.DisclosureAccepted = true; break;
                }
            else if (f.Feature is IngestionReviewViewModel ingestion)
            {
                if (operand == "source") { var old = ingestion.Source; ingestion.Source = old! with { Id = "later" }; ingestion.Source = old; }
                else f.InputAba();
            }
            f.Feature.Status = "later input";
        }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed && e.PropertyName == nameof(f.Feature.IsBusy)) Edit(); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed && e.PropertyName == nameof(f.Feature.IsBusy)) Edit(); };
        f.Feature.PropertyChanging += changing; f.Feature.PropertyChanged += onChanged;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; Assert.True(fired); Assert.Equal(0, calls); Assert.False(f.Returned()); Assert.False(f.Feature.IsBusy); Assert.Equal("later input", f.Feature.Status); }
        catch (Exception error) { first = error; }
        finally { await SettlePostReturn(first, () => { f.Feature.PropertyChanging -= changing; f.Feature.PropertyChanged -= onChanged; }, original); }
    }

    [Theory]
    [InlineData("weather", false)] [InlineData("weather", true)] [InlineData("ingestion", false)] [InlineData("ingestion", true)]
    public async Task PostReturnBusyActorAbaCannotDispatch(string name, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase(name, session); var fired = false; var calls = 0;
        void Switch() { if (fired) return; fired = true; var old = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = old; }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed && e.PropertyName == nameof(f.Feature.IsBusy)) Switch(); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed && e.PropertyName == nameof(f.Feature.IsBusy)) Switch(); };
        f.Feature.PropertyChanging += changing; f.Feature.PropertyChanged += onChanged;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; Assert.True(fired); Assert.Equal(0, calls); Assert.False(f.Feature.IsBusy); }
        catch (Exception error) { first = error; }
        finally { await SettlePostReturn(first, () => { f.Feature.PropertyChanging -= changing; f.Feature.PropertyChanged -= onChanged; }, original); }
    }

    [Theory]
    [InlineData("weather", "profile-aba")] [InlineData("weather", "account-aba")] [InlineData("weather", "input-aba")]
    [InlineData("weather", "clear")] [InlineData("weather", "profile-choice")] [InlineData("weather", "dispose")]
    [InlineData("ingestion", "profile-aba")] [InlineData("ingestion", "account-aba")] [InlineData("ingestion", "input-aba")]
    [InlineData("ingestion", "clear")] [InlineData("ingestion", "profile-choice")] [InlineData("ingestion", "dispose")]
    public async Task PostReturnPendingOwnerRetirementPreservesLaterViewAndAnyActuallyReturnedDto(string name, string cause)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase(name, session); using var reply = f.Reply(); var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        gateway.Route = (_, _) => { calls++; entered.TrySetResult(); return response.Task; };
        var original = f.Submit(); Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            switch (cause)
            {
                case "profile-aba": var profile = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile; break;
                case "account-aba": var account = session.Account!; session.Account = account with { DisplayName = "Other actor" }; session.Account = account; break;
                case "input-aba": f.InputAba(); break;
                case "clear": f.Feature.ClearPrivateContext(); break;
                case "profile-choice": session.ProfileChoice = session.Profiles[1]; break;
                case "dispose": f.Feature.Dispose(); break;
            }
            f.SeedLater(); f.Feature.Status = "later owner";
            response.TrySetResult(reply); await original;
            Assert.Equal(new[] { "later" }, f.Values()); Assert.Equal("later owner", f.Feature.Status); Assert.Equal(1, calls);
            if (cause is not ("profile-choice" or "dispose"))
            { Assert.True(f.Returned()); Assert.True(f.Retired()); Assert.Equal(f.Expected, f.ReturnedValues()); }
            // Cancellation may prevent PlatformClient from returning a DTO. It is never fabricated from HTTP arrival.
            if (f.Returned()) Assert.Equal(f.Expected, f.ReturnedValues());
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettlePostReturn(first, () => { }, original); }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public async Task ForecastChangingOrChangedCallbacksCannotRepopulateOrOverwriteANewerStatus(bool status, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase("weather", session); var weather = (WeatherViewModel)f.Feature; var fired = false;
        var property = status ? nameof(weather.Status) : nameof(weather.Forecast);
        void Switch()
        {
            if (fired) return; fired = true; session.ProfileChoice = session.Profiles[1]; f.SeedLater(); weather.Status = "new private view";
        }
        PropertyChangingEventHandler changing = (_, e) => { if (!changed && e.PropertyName == property) Switch(); };
        PropertyChangedEventHandler onChanged = (_, e) => { if (changed && e.PropertyName == property) Switch(); };
        weather.PropertyChanging += changing; weather.PropertyChanged += onChanged;
        using var reply = f.Reply(); var entered = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; }; Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(original.IsCompleted); response.TrySetResult(reply); await original; Assert.True(fired); Assert.Equal(new[] { "later" }, f.Values());
            Assert.Equal("new private view", weather.Status); Assert.True(f.Returned()); Assert.True(f.Retired()); Assert.Null(f.RequestFailure());
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettlePostReturn(first, () => { weather.PropertyChanging -= changing; weather.PropertyChanged -= onChanged; }, original); }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task FetchAddOrReplaceUsesTheOriginalCollectionAndStopsAfterAContextCallback(bool replace)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase("ingestion", session); var ingestion = (IngestionReviewViewModel)f.Feature;
        // The actual returned IDs are read from this synthetic response, not guessed from implementation order.
        using (var reply = f.Reply())
        {
            var rows = JsonSerializer.Deserialize(await reply.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), PlatformJsonContext.Default.IngestionProposalDtoArray)!;
            if (replace) ingestion.Proposals.Add(rows[0] with { Identifier = "previous" });
        }
        var originalRows = ingestion.Proposals; var changed = false; var delivered = 0;
        NotifyCollectionChangedEventHandler retire = (_, e) =>
        {
            if (changed || e.Action != (replace ? NotifyCollectionChangedAction.Replace : NotifyCollectionChangedAction.Add)) return;
            changed = true; session.ProfileChoice = session.Profiles[1]; f.SeedLater(); ingestion.Status = "new collection";
        };
        NotifyCollectionChangedEventHandler second = (sender, e) => { Assert.Same(originalRows, sender); delivered++; };
        originalRows.CollectionChanged += retire; originalRows.CollectionChanged += second;
        using var responseValue = f.Reply(); var entered = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; }; Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(original.IsCompleted); response.TrySetResult(responseValue); await original; Assert.True(changed); Assert.Equal(1, delivered); Assert.NotSame(originalRows, ingestion.Proposals);
            Assert.Equal(new[] { "later" }, f.Values()); Assert.Equal("new collection", ingestion.Status); Assert.True(f.Returned()); Assert.True(f.Retired());
            Assert.Equal(f.Expected, f.ReturnedValues()); Assert.Single(originalRows);
            // An already dispatched old listener event is not revoked. No later returned row is appended to either view.
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(responseValue); await SettlePostReturn(first, () => { originalRows.CollectionChanged -= retire; originalRows.CollectionChanged -= second; }, original); }
    }

    [Theory]
    [InlineData("weather")] [InlineData("ingestion")]
    public async Task KnownPostReturnCallbackFailureRemainsFirstAndUsesATruthfulResultStatus(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase(name, session); var failure = new InvalidOperationException("Synthetic return observer");
        PropertyChangingEventHandler scalar = (_, e) => { if (e.PropertyName == nameof(WeatherViewModel.Forecast)) throw failure; };
        NotifyCollectionChangedEventHandler rows = (_, _) => throw failure;
        f.Feature.PropertyChanging += scalar;
        var collection = (f.Feature as IngestionReviewViewModel)?.Proposals; if (collection is not null) collection.CollectionChanged += rows;
        var calls = 0; gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = f.Submit(); try { await original; } catch (Exception error) { observed = error; }
            Assert.Same(failure, observed); Assert.Same(failure, f.PresentationError()); Assert.True(f.Returned()); Assert.True(f.Post()!.IsCompletedSuccessfully);
            Assert.True(f.PresentationFailed()); Assert.False(f.Retired()); Assert.Null(f.RequestFailure()); Assert.Equal(f.Expected, f.ReturnedValues());
            Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), f.Feature.Status);
            Assert.NotEqual(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), f.Feature.Status);
            Assert.False(f.Feature.IsBusy); Assert.Equal(1, calls);
        }
        catch (Exception error) { first = error; }
        finally
        {
            await SettlePostReturn(first, () =>
            {
                f.Feature.PropertyChanging -= scalar;
                if (collection is not null) collection.CollectionChanged -= rows;
            }, original, observed);
        }
    }

    [Theory]
    [InlineData("weather")] [InlineData("ingestion")]
    public async Task KnownPostReturnFailureAfterActorSwitchCannotReplaceTheNewStatus(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase(name, session); var failure = new InvalidOperationException("Synthetic retired return observer"); var fired = false;
        void SwitchAndThrow() { if (fired) return; fired = true; session.ProfileChoice = session.Profiles[1]; f.SeedLater(); f.Feature.Status = "new actor"; throw failure; }
        PropertyChangingEventHandler scalar = (_, e) => { if (e.PropertyName == nameof(WeatherViewModel.Forecast)) SwitchAndThrow(); };
        NotifyCollectionChangedEventHandler rows = (_, _) => SwitchAndThrow();
        f.Feature.PropertyChanging += scalar;
        var collection = (f.Feature as IngestionReviewViewModel)?.Proposals; if (collection is not null) collection.CollectionChanged += rows;
        gateway.Route = (_, _) => Task.FromResult(f.Reply()); Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = f.Submit(); try { await original; } catch (Exception error) { observed = error; }
            Assert.Same(failure, observed); Assert.Same(failure, f.PresentationError()); Assert.True(fired); Assert.True(f.Returned()); Assert.True(f.PresentationFailed());
            Assert.Equal(new[] { "later" }, f.Values()); Assert.Equal("new actor", f.Feature.Status); Assert.Equal(f.Expected, f.ReturnedValues()); Assert.Null(f.RequestFailure());
        }
        catch (Exception error) { first = error; }
        finally
        {
            await SettlePostReturn(first, () =>
            {
                f.Feature.PropertyChanging -= scalar;
                if (collection is not null) collection.CollectionChanged -= rows;
            }, original, observed);
        }
    }

    [Theory]
    [InlineData("weather")] [InlineData("ingestion")]
    public async Task TransportFailureHasNoFabricatedReturnOrAutomaticReplay(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase(name, session); var failure = new HttpRequestException("Synthetic response loss after possible service effect"); var calls = 0;
        gateway.Route = (_, _) => { calls++; return Task.FromException<HttpResponseMessage>(failure); };
        await f.Submit(); Assert.Equal(1, calls); Assert.False(f.Returned()); Assert.Empty(f.ReturnedValues()); Assert.Same(failure, f.RequestFailure());
        Assert.False(f.PresentationFailed()); Assert.Equal(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), f.Feature.Status); Assert.False(f.Feature.IsBusy);
        // Absence of a returned DTO asserts no commit outcome; no retry, rollback or server-status claim is made.
    }

    [Theory]
    [InlineData("weather")] [InlineData("ingestion")]
    public async Task KnownPostReturnKeepsCallbackThenStatusThenBusyCleanupFailureInOrder(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase(name, session);
        var bodyFailure = new InvalidOperationException("Original result callback");
        var statusFailure = new ArgumentException("Later factual status callback");
        var busyFailure = new InvalidOperationException("Later Busy cleanup callback");
        PropertyChangingEventHandler properties = (_, e) =>
        {
            if (e.PropertyName == nameof(WeatherViewModel.Forecast)) throw bodyFailure;
            if (e.PropertyName == nameof(f.Feature.Status) && f.PresentationFailed()) throw statusFailure;
            if (e.PropertyName == nameof(f.Feature.IsBusy) && f.Feature.IsBusy && f.Returned()) throw busyFailure;
        };
        NotifyCollectionChangedEventHandler rows = (_, _) => throw bodyFailure;
        f.Feature.PropertyChanging += properties;
        var collection = (f.Feature as IngestionReviewViewModel)?.Proposals; if (collection is not null) collection.CollectionChanged += rows;
        var calls = 0; gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = f.Submit(); try { await original; } catch (Exception error) { observed = error; }
            var aggregate = Assert.IsType<AggregateException>(observed);
            Assert.Equal(new Exception[] { bodyFailure, statusFailure, busyFailure }, aggregate.InnerExceptions);
            Assert.True(f.Returned()); Assert.True(f.PresentationFailed()); Assert.Same(bodyFailure, f.PresentationError()); Assert.Equal(f.Expected, f.ReturnedValues());
            Assert.False(f.Feature.IsBusy); Assert.Equal(1, calls);
        }
        catch (Exception error) { first = error; }
        finally
        {
            await SettlePostReturn(first, () =>
            { f.Feature.PropertyChanging -= properties; if (collection is not null) collection.CollectionChanged -= rows; }, original, observed);
        }
    }

    [Fact]
    public async Task ExistingAvailabilityGetWithoutTheOptInKeepsItsOriginalFailureStatusPolicy()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var weather = new WeatherViewModel(session); var failure = new InvalidOperationException("Synthetic availability observer"); var calls = 0;
        PropertyChangingEventHandler changing = (_, e) => { if (e.PropertyName == nameof(weather.Availability)) throw failure; };
        weather.PropertyChanging += changing;
        gateway.Route = (request, _) =>
        {
            calls++; Assert.Equal(HttpMethod.Get, request.Method); Assert.EndsWith("/weather/availability", request.RequestUri!.AbsolutePath);
            return Task.FromResult(PresentationJson(new WeatherAvailabilityDto(true, "available", "Synthetic availability"), PlatformJsonContext.Default.WeatherAvailabilityDto));
        };
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = weather.CheckAvailabilityCommand.ExecuteAsync(null); try { await original; } catch (Exception error) { observed = error; }
            Assert.Same(failure, observed); Assert.Null(weather.LastForecastRequest); Assert.Null(weather.Availability);
            Assert.Equal(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), weather.Status);
            Assert.False(weather.IsBusy); Assert.Equal(1, calls);
        }
        catch (Exception error) { first = error; }
        finally { await SettlePostReturn(first, () => weather.PropertyChanging -= changing, original, observed); }
    }


    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ForecastValidationKeepsTheActualDayChoicePolicyCapturedBeforeBusy(bool originallyInvalid)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var f = PostCase("weather", session); var weather = (WeatherViewModel)f.Feature;
        weather.Days = originallyInvalid ? 8 : 3; var changed = false; var calls = 0; int? sentDays = null;
        PropertyChangingEventHandler changing = (_, e) =>
        {
            if (changed || e.PropertyName != nameof(weather.IsBusy)) return;
            changed = true;
            if (originallyInvalid) weather.DayChoices[0] = 8;
            else weather.DayChoices[2] = 99;
        };
        weather.PropertyChanging += changing;
        gateway.Route = async (request, ct) =>
        {
            calls++; using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            sentDays = json.RootElement.GetProperty("days").GetInt32(); return f.Reply();
        };
        Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await original; Assert.True(changed); Assert.False(weather.IsBusy);
            Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7 }, weather.LastForecastRequest!.DayChoices);
            if (originallyInvalid)
            {
                Assert.Equal(0, calls); Assert.Null(sentDays); Assert.False(f.Returned()); Assert.Null(f.Post());
                Assert.Equal(AppText.Get("ui.enter.decimal.latitude.90.to.90.longitude.180.to.180.and.one.to"), weather.Status);
            }
            else { Assert.Equal(1, calls); Assert.Equal(3, sentDays); Assert.True(f.Returned()); Assert.Equal(f.Expected, f.Values()); }
        }
        catch (Exception error) { first = error; }
        finally { await SettlePostReturn(first, () => weather.PropertyChanging -= changing, original); }
    }

}
