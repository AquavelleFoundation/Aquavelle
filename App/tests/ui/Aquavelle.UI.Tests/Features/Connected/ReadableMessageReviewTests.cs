// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Real review root/view/approval/journal with synthetic transport. ALL SOURCE CASES UNRUN.
public sealed partial class CloudSessionTests
{
    private const string ReadableBody = "  Café 🌱\nSecond line \u05e9\u05dc\u05d5\u05dd  ";
    private static string ReadableArea(string capability) => capability == "community.message.send" ? "community" : "app-services";
    private static PreparedActionDto ReadablePreparation(CloudSessionViewModel session, string capability)
    {
        var target = Guid.NewGuid(); var arguments = new Dictionary<string, object>();
        arguments[capability switch { "community.message.send" => "recipientProfileId", "market.enquiry.send" => "listingId", "haven.enquiry.send" => "placeId", _ => "enquiryId" }] = target;
        var revision = capability is "market.enquiry.send" or "haven.enquiry.send";
        if (revision) arguments["expectedRevision"] = 7L;
        arguments["body"] = ReadableBody;
        if (capability == "community.message.send") arguments["language"] = "ta-IN";
        return new() { Id = Guid.NewGuid(), CapabilityId = capability, OwnerProfileId = session.CurrentProfile!.Id,
            ResourceId = target, ResourceRevision = revision ? 7 : null, Summary = "Server's exact selected destination summary",
            Arguments = JsonSerializer.SerializeToElement(arguments), PayloadSha256 = new('b', 64), ApprovalToken = new('c', 64),
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10) };
    }
    private static PreparedActionDto ReadableArguments(PreparedActionDto original, string json)
    { using var document = JsonDocument.Parse(json); return original with { Arguments = document.RootElement.Clone() }; }
    private static void ReadableSettle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static T ReadableControl<T>(ActionReviewView view, string name) where T : Control =>
        view.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static void ReadableWindow(ActionReviewViewModel review, Action<ActionReviewView, Window> inspect)
    {
        var view = new ActionReviewView { DataContext = review }; var window = new Window { Width = 900, Height = 1000, Content = new ScrollViewer { Content = view } };
        Exception? first = null;
        try { window.Show(); ReadableSettle(window); inspect(view, window); }
        catch (Exception error) { first = error; }
        finally { var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first); cleanup.Attempt(window.Close); cleanup.ThrowIfFailed(); }
    }
    [AvaloniaTheory]
    [InlineData("community.message.send")] [InlineData("market.enquiry.send")] [InlineData("haven.enquiry.send")]
    [InlineData("market.enquiry.reply")] [InlineData("haven.enquiry.reply")]
    public async Task FiveActualMessagePreparationsBindExactMultilineBodyAndCapturedDestinationWithoutJsonEscapes(string capability)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var actor = session.CurrentProfile!; var preparation = ReadablePreparation(session, capability);
        review.Present(ReadableArea(capability), preparation);
        var display = review.Display;
        Assert.True(display.HasReadableMessage); Assert.False(display.ShowRawArguments);
        Assert.Equal(actor.Id, display.FromProfileId); Assert.Equal(actor.DisplayName, display.FromDisplayName);
        Assert.Equal(preparation.ResourceId, display.DestinationId); Assert.Equal(preparation.ResourceRevision, display.ResourceRevision);
        Assert.Equal(preparation.ExpiresAtUtc, display.ExpiresAtUtc); Assert.Equal(ReadableBody, display.Body);
        Assert.Equal(capability == "community.message.send" ? "ta-IN" : null, display.Language);
        Assert.Equal(preparation.Arguments.GetRawText(), display.Arguments);
        ReadableWindow(review, (view, _) =>
        {
            Assert.Same(display, view.FindControl<ContentControl>("PreparedReviewDisplay")!.Content);
            Assert.Equal(ReadableBody, ReadableControl<SelectableTextBlock>(view, "ReviewedMessageBody").Text);
            Assert.False(ReadableControl<TextBox>(view, "RequiredRawArguments").IsEffectivelyVisible);
            var technical = ReadableControl<Expander>(view, "OptionalTechnicalDetails");
            Assert.True(technical.IsVisible); Assert.False(technical.IsExpanded);
        });
        Assert.Equal(1, gateway.AccountRequests); Assert.True(review.CanApproveCurrentAction);
    }
    [AvaloniaTheory]
    [InlineData("extra")] [InlineData("duplicate")] [InlineData("missing")] [InlineData("wrong-body-type")]
    [InlineData("wrong-revision-type")] [InlineData("resource")] [InlineData("revision")] [InlineData("area")]
    [InlineData("unknown-capability")] [InlineData("nul")] [InlineData("oversized")]
    public async Task IncompleteOrExtendedSchemasKeepFullRawArgumentsProminentAndNeverPretendPartialFriendlyCompleteness(string invalid)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var preparation = ReadablePreparation(session, "market.enquiry.send");
        var json = preparation.Arguments.GetRawText(); var id = preparation.ResourceId!.Value.ToString("D"); var area = "app-services";
        preparation = invalid switch
        {
            "extra" => ReadableArguments(preparation, json[..^1] + ",\"audience\":\"public\"}"),
            "duplicate" => ReadableArguments(preparation, json[..^1] + ",\"body\":\"Another exact value\"}"),
            "missing" => ReadableArguments(preparation, "{\"listingId\":\"" + id + "\",\"expectedRevision\":7}"),
            "wrong-body-type" => ReadableArguments(preparation, "{\"listingId\":\"" + id + "\",\"expectedRevision\":7,\"body\":false}"),
            "wrong-revision-type" => ReadableArguments(preparation, "{\"listingId\":\"" + id + "\",\"expectedRevision\":\"7\",\"body\":\"Exact body\"}"),
            "resource" => preparation with { ResourceId = Guid.NewGuid() },
            "revision" => preparation with { ResourceRevision = 8 },
            "unknown-capability" => preparation with { CapabilityId = "market.future.message" },
            "nul" => preparation with { Arguments = JsonSerializer.SerializeToElement(new { listingId = preparation.ResourceId, expectedRevision = 7, body = "A\0B" }) },
            "oversized" => preparation with { Arguments = JsonSerializer.SerializeToElement(new { listingId = preparation.ResourceId, expectedRevision = 7, body = new string('x', 5001) }) },
            _ => preparation
        };
        if (invalid == "area") area = "content";
        review.Present(area, preparation); var display = review.Display;
        Assert.False(display.HasReadableMessage); Assert.True(display.ShowRawArguments); Assert.Equal("", display.Body);
        Assert.Equal(preparation.Arguments.GetRawText(), review.Arguments); Assert.Equal(preparation.Summary, review.Summary);
        ReadableWindow(review, (view, _) =>
        {
            var raw = ReadableControl<TextBox>(view, "RequiredRawArguments");
            Assert.True(raw.IsEffectivelyVisible); Assert.Equal(preparation.Arguments.GetRawText(), raw.Text); Assert.True(raw.IsReadOnly);
            Assert.False(ReadableControl<Expander>(view, "OptionalTechnicalDetails").IsVisible);
        });
        Assert.Equal(1, gateway.AccountRequests); // No projection lookup, approval or recipient resolution.
    }
    [AvaloniaTheory] [InlineData("language")] [InlineData("community-revision")] [InlineData("reply-revision")] [InlineData("empty-id")]
    public async Task CommunityAndReplyMetadataMustFitTheirActualClosedPreparationContract(string invalid)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        var capability = invalid == "reply-revision" ? "haven.enquiry.reply" : "community.message.send";
        var preparation = ReadablePreparation(session, capability);
        if (invalid == "language") preparation = preparation with { Arguments = JsonSerializer.SerializeToElement(new { recipientProfileId = preparation.ResourceId, body = "Exact body", language = "not a language" }) };
        else if (invalid == "empty-id") preparation = preparation with { ResourceId = Guid.Empty, Arguments = JsonSerializer.SerializeToElement(new { recipientProfileId = Guid.Empty, body = "Exact body", language = "en" }) };
        else preparation = preparation with { ResourceRevision = 1 };
        review.Present(ReadableArea(capability), preparation);
        Assert.False(review.Display.HasReadableMessage); Assert.Equal(preparation.Arguments.GetRawText(), review.Display.Arguments);
    }
    [AvaloniaTheory] [InlineData("Summary")] [InlineData("Arguments")] [InlineData("Context")] [InlineData("PayloadIdentity")]
    public async Task EqualPublicDisplayAssignmentsRemainTrueNoOpsAndUnequalAssignmentsExposeRawWithoutChangingTheEffect(string property)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var preparation = ReadablePreparation(session, "market.enquiry.send"); review.Present("app-services", preparation);
        var exact = review.Display; var journal = review.CaptureDraft(); var notices = new List<string?>();
        PropertyChangedEventHandler changed = (_, args) => notices.Add(args.PropertyName);
        PropertyChangingEventHandler changing = (_, args) => Assert.NotEqual(nameof(review.Display), args.PropertyName);
        review.PropertyChanged += changed; review.PropertyChanging += changing;
        try
        {
            void Assign(string value)
            { if (property == "Summary") review.Summary = value; else if (property == "Arguments") review.Arguments = value; else if (property == "Context") review.Context = value; else review.PayloadIdentity = value; }
            var old = property switch { "Summary" => review.Summary, "Arguments" => review.Arguments, "Context" => review.Context, _ => review.PayloadIdentity };
            Assign(old); Assert.Same(exact, review.Display); Assert.Empty(notices); Assert.True(review.CanApproveCurrentAction);
            Assign(old + " altered display"); Assert.False(review.Display.HasReadableMessage); Assert.Equal(nameof(review.Display), notices[0]);
            Assert.Equal(property, notices[1]); Assert.True(review.CanApproveCurrentAction);
            Assert.True(JsonNode.DeepEquals(journal["preparation"], review.CaptureDraft()["preparation"]));
        }
        finally { review.PropertyChanged -= changed; review.PropertyChanging -= changing; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task AFirstDisplayChangedCallbackCannotLeaveTheOldBoundBodyAfterNestedPresentOrClear(bool clear)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var first = ReadablePreparation(session, "market.enquiry.send");
        var later = ReadablePreparation(session, "haven.enquiry.reply") with { Summary = "Later review" };
        later = ReadableArguments(later, JsonSerializer.Serialize(new { enquiryId = later.ResourceId, body = "Later exact body" }));
        ReadableWindow(review, (view, window) =>
        {
            var fired = false;
            PropertyChangedEventHandler reenter = (_, args) =>
            {
                if (fired || args.PropertyName != nameof(review.Display)) return; fired = true;
                if (clear) review.ClearPrivateContext(); else review.Present("app-services", later);
            };
            review.PropertyChanged += reenter;
            try { review.Present("app-services", first); }
            finally { review.PropertyChanged -= reenter; }
            ReadableSettle(window); Assert.True(fired);
            Assert.Same(review.Display, view.FindControl<ContentControl>("PreparedReviewDisplay")!.Content);
            if (clear) { Assert.False(review.IsOpen); Assert.Equal("", review.Display.Body); Assert.Equal("", review.Display.Arguments); }
            else { Assert.True(review.IsOpen); Assert.Equal("Later exact body", review.Display.Body); Assert.Equal("Later exact body", ReadableControl<SelectableTextBlock>(view, "ReviewedMessageBody").Text); }
        });
    }
    [AvaloniaFact]
    public async Task DisplayProjectionNeverSwallowsDisposedArgumentFailureOrOwnerMismatchAndDoesNotReplaceAnEarlierRoot()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var preparation = ReadablePreparation(session, "market.enquiry.send"); review.Present("app-services", preparation);
        var display = review.Display; var journal = review.CaptureDraft();
        var document = JsonDocument.Parse(preparation.Arguments.GetRawText()); var invalid = preparation with { Arguments = document.RootElement }; document.Dispose();
        Assert.Throws<ObjectDisposedException>(() => review.Present("app-services", invalid)); Assert.Same(display, review.Display);
        Assert.Throws<InvalidDataException>(() => review.Present("app-services", preparation with { OwnerProfileId = Guid.NewGuid() }));
        Assert.Same(display, review.Display); Assert.True(JsonNode.DeepEquals(journal, review.CaptureDraft()));
    }
    [AvaloniaFact]
    public async Task ReadableHostRestoreStaysInspectionOnlyAndUnknownCloseRetainsTheSameOriginalReviewAndReceipt()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var source = new ActionReviewViewModel(session); var preparation = ReadablePreparation(session, "market.enquiry.send");
        Assert.NotNull(source.PresentOwned("app-services", preparation, presentationCurrent: () => true)); var draft = source.CaptureDraft();
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(draft);
        Assert.True(restored.Display.HasReadableMessage); Assert.Equal(ReadableBody, restored.Display.Body); Assert.False(restored.CanApproveCurrentAction);
        var sends = 0; gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("Restored inspection must not send"); };
        await restored.ApproveCommand.ExecuteAsync(null); Assert.Equal(0, sends);
        var unknown = source.CaptureDraft(); unknown["attempted"] = true;
        using var recovery = new ActionReviewViewModel(session); recovery.RestoreDraft(unknown); var before = recovery.Display; var originalRecord = recovery.CaptureDraft();
        recovery.CloseCommand.Execute(null);
        Assert.True(recovery.IsOpen); Assert.Same(before, recovery.Display); Assert.Equal("unknown", recovery.Receipt!.Status);
        Assert.False(recovery.CanApproveCurrentAction); Assert.True(JsonNode.DeepEquals(originalRecord, recovery.CaptureDraft())); Assert.Equal(0, sends);
    }
    [AvaloniaFact]
    public async Task ReadableFieldsDoNotReplaceOriginalApprovalWireJournalOrKnownReceiptTasks()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var preparation = ReadablePreparation(session, "market.enquiry.send");
        review.PresentOwned("app-services", preparation, presentationCurrent: () => true);
        var journals = 0; JsonObject? journal = null; review.PersistBeforeEffectAsync = _ => { journals++; journal = review.CaptureDraft(); return Task.CompletedTask; };
        var calls = 0; JsonObject? requestBody = null;
        gateway.Route = async (request, ct) =>
        {
            calls++; Assert.Equal($"/api/v1/app-services/actions/{preparation.Id:D}/execute", request.RequestUri!.AbsolutePath);
            requestBody = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            return PresentationJson(new ActionReceiptDto { ActionId = preparation.Id, Status = "succeeded", Message = "Known exact result" }, PlatformJsonContext.Default.ActionReceiptDto);
        };
        var originalDisplay = review.Display; var original = review.ApproveCommand.ExecuteAsync(null); await original;
        var operation = review.LastApprovalOperation!;
        Assert.Equal(1, calls); Assert.Equal(1, journals); Assert.True(operation.SendTask!.IsCompletedSuccessfully);
        Assert.Same(original, operation.ActualFullTask); Assert.Same(preparation, operation.Preparation); Assert.Same(operation.ReturnedReceipt, review.Receipt);
        Assert.Equal(preparation.ApprovalToken, requestBody!["approvalToken"]!.GetValue<string>());
        Assert.Equal(operation.Key, Guid.Parse(requestBody["idempotencyKey"]!.GetValue<string>()));
        Assert.True(journal!["attempted"]!.GetValue<bool>()); Assert.True(JsonNode.DeepEquals(journal["preparation"], review.CaptureDraft()["preparation"]));
        Assert.Same(originalDisplay, review.Display); Assert.False(review.CanApproveCurrentAction);
    }
    [AvaloniaTheory] [InlineData("actor-aba")] [InlineData("account")] [InlineData("clear")] [InlineData("stop")] [InlineData("dispose")]
    public async Task ActualRetirementBoundariesRebindTheWholeDisplayToTheSafeRootWithoutKeepingOldPrivateText(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var preparation = ReadablePreparation(session, "market.enquiry.send"); review.Present("app-services", preparation);
        Task? stopped = null;
        ReadableWindow(review, (view, window) =>
        {
            var oldDisplay = review.Display; Assert.True(oldDisplay.HasReadableMessage);
            if (boundary == "actor-aba") { var original = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = original; }
            else if (boundary == "account") session.Account = session.Account! with { DisplayName = "Later account data" };
            else if (boundary == "clear") review.ClearPrivateContext();
            else if (boundary == "stop") { var failures = new PresentationCleanup(); stopped = review.BeginStop(failures); failures.ThrowIfFailed(); }
            else review.Dispose();
            ReadableSettle(window);
            Assert.NotSame(oldDisplay, review.Display); Assert.Same(review.Display, view.FindControl<ContentControl>("PreparedReviewDisplay")!.Content);
            Assert.False(review.Display.HasReadableMessage); Assert.Equal("", review.Display.Body); Assert.Equal("", review.Display.Arguments);
            Assert.False(review.CanApproveCurrentAction); Assert.Null(review.CaptureDraft()["preparation"]);
        });
        if (stopped is not null) await stopped;
        Assert.Equal(1, gateway.AccountRequests);
    }

    [AvaloniaFact]
    public async Task CapturedJournalAndApprovalTaskSurviveActorAbaWithoutRepublishingOrSendingTheOldReadableMessage()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var preparation = ReadablePreparation(session, "market.enquiry.send");
        review.PresentOwned("app-services", preparation, presentationCurrent: () => true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonObject? originalRecord = null; review.PersistBeforeEffectAsync = _ => { originalRecord = review.CaptureDraft(); started.TrySetResult(); return released.Task; };
        var sends = 0; gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("Retired actor must not send"); };
        Task? original = null; Exception? first = null;
        try
        {
            original = review.ApproveCommand.ExecuteAsync(null);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = review.LastApprovalOperation!; Assert.Same(released.Task, work.JournalTask);
            var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor;
            Assert.Equal("", review.Display.Body); Assert.False(review.CanApproveCurrentAction);
            released.TrySetResult(); await original;
            Assert.Equal(0, sends); Assert.Null(work.SendTask); Assert.Same(original, work.ActualFullTask);
            Assert.True(work.JournalTask!.IsCompleted); Assert.True(originalRecord!["attempted"]!.GetValue<bool>());
            var captured = originalRecord["preparation"]!.Deserialize(PlatformJsonContext.Default.PreparedActionDto)!;
            Assert.Equal(preparation.OwnerProfileId, captured.OwnerProfileId); Assert.Equal(preparation.Arguments.GetRawText(), captured.Arguments.GetRawText());
            Assert.Null(review.CaptureDraft()["preparation"]); Assert.Equal("", review.Display.Arguments);
        }
        catch (Exception error) { first = error; throw; }
        finally { released.TrySetResult(); await SettlePostReturn(first, () => { }, original); }
    }

    [AvaloniaFact]
    public async Task AnEarlierActorChangedObserverCanPublishANewerReviewWithoutTheOldRetirementNoticeClearingIt()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        ActionReviewViewModel? receiver = null; PreparedActionDto? later = null; var fired = false;
        PropertyChangedEventHandler earlier = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(session.Account) || receiver is null) return;
            fired = true; receiver.Present("app-services", later!);
        };
        session.PropertyChanged += earlier; // Before the review's own post-retirement observer.
        try
        {
            using var review = new ActionReviewViewModel(session); receiver = review;
            review.Present("app-services", ReadablePreparation(session, "market.enquiry.send"));
            later = ReadablePreparation(session, "haven.enquiry.reply") with { Summary = "Newer actual actor review" };
            later = ReadableArguments(later, JsonSerializer.Serialize(new { enquiryId = later.ResourceId, body = "Newer exact message" }));
            ReadableWindow(review, (view, window) =>
            {
                session.Account = session.Account! with { DisplayName = "Updated same-account record" }; ReadableSettle(window);
                Assert.True(fired); Assert.True(review.IsOpen); Assert.Equal("Newer exact message", review.Display.Body);
                Assert.Same(review.Display, view.FindControl<ContentControl>("PreparedReviewDisplay")!.Content);
                Assert.Equal("Newer exact message", ReadableControl<SelectableTextBlock>(view, "ReviewedMessageBody").Text);
            });
        }
        finally { session.PropertyChanged -= earlier; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task PostRetirementDisplayFailureKeepsRawFirstAndStopStillReturnsItsActualJoin(bool dispose)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); review.Present("app-services", ReadablePreparation(session, "market.enquiry.send"));
        var first = new IOException("Original post-retirement display observer"); var calls = 0;
        PropertyChangedEventHandler failing = (_, args) => { if (args.PropertyName == nameof(review.Display)) { calls++; throw first; } };
        review.PropertyChanged += failing; Task? joined = null;
        try
        {
            if (dispose) Assert.Same(first, Assert.Throws<IOException>(review.Dispose));
            else
            {
                var failures = new PresentationCleanup(); joined = review.BeginStop(failures);
                Assert.NotNull(joined); Assert.Same(first, Assert.Throws<IOException>(failures.ThrowIfFailed));
            }
            Assert.Equal("", review.Display.Body); Assert.Equal("", review.Display.Arguments); Assert.False(review.CanApproveCurrentAction);
            Assert.Equal(1, calls);
        }
        finally { review.PropertyChanged -= failing; if (joined is not null) await joined; }
    }

}
