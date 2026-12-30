// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;

namespace Aquavelle.UI.Tests.Features.Connected;

// Authored managed command/HTTP-substitution cases only. No edge, provider, engine,
// server revocation, durable recovery, native operation or physical settlement is exercised.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData("observations")]
    [InlineData("capabilities")]
    [InlineData("prepare-command")]
    [InlineData("enrollment")]
    public async Task AssistantConnectorRequestPublishesOnlyItsUnchangedOriginalTarget(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); var calls = 0; EquipmentCommandInput? sent = null;
        gateway.Route = async (request, ct) =>
        {
            calls++; Assert.Equal(ConnectorSelectionPath(kind, selected.A.Id), request.RequestUri!.AbsolutePath);
            Assert.Equal(kind is "observations" or "capabilities" ? HttpMethod.Get : HttpMethod.Post, request.Method);
            if (kind == "prepare-command") sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.EquipmentCommandInput);
            return ConnectorSelectionReply(kind, selected.A, session.CurrentProfile!.Id);
        };
        var original = InvokeConnectorSelection(editor, kind); await original;
        var work = editor.LastConnectorOperation!;
        Assert.Same(original, work.ActualFullTask); Assert.Same(selected.A, work.Connector);
        Assert.NotNull(work.OriginalRequestTask); Assert.True(work.OriginalRequestTask.IsCompleted);
        Assert.NotNull(work.ActualReturnedValue); Assert.Null(work.FirstFailure); Assert.Equal(1, calls);
        if (kind == "observations") Assert.All(editor.Observations, item => Assert.Equal(selected.A.Id, item.ConnectorId));
        if (kind == "capabilities") { Assert.Equal(2, editor.EquipmentCapabilities.Count); Assert.Same(editor.EquipmentCapabilities[0], editor.EquipmentCapability); }
        if (kind == "prepare-command")
        {
            Assert.True(review.IsOpen); Assert.Equal("mqtt.command", sent!.CapabilityId); Assert.Equal(7, sent.ExpectedObservationVersion);
            Assert.Equal("switch.original", sent.Arguments.GetProperty("entityId").GetString()); Assert.Equal(1, sent.Arguments.GetProperty("value").GetInt32());
        }
        if (kind == "enrollment")
        { Assert.Equal("token-A", editor.EnrollmentToken); Assert.False(editor.RevealEnrollment); Assert.DoesNotContain("token-A", editor.CaptureDraft().ToJsonString()); }
        Assert.False(editor.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData("observations", false)] [InlineData("observations", true)]
    [InlineData("capabilities", false)] [InlineData("capabilities", true)]
    [InlineData("prepare-command", false)] [InlineData("prepare-command", true)]
    [InlineData("enrollment", false)] [InlineData("enrollment", true)]
    public async Task AssistantConnectorLateReturnCannotPopulateAnotherSelectionOrTheSameSelectionAfterABA(string kind, bool returnToA)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); var entered = PresentationSignal(); var release = PresentationSignal(); var calls = 0;
        gateway.Route = async (request, _) =>
        { calls++; Assert.Equal(ConnectorSelectionPath(kind, selected.A.Id), request.RequestUri!.AbsolutePath); entered.TrySetResult(); await release.Task; return ConnectorSelectionReply(kind, selected.A, session.CurrentProfile!.Id); };
        var original = InvokeConnectorSelection(editor, kind);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            editor.Connector = selected.B; if (returnToA) editor.Connector = selected.A;
            editor.EnrollmentToken = "current-selection-token"; editor.RevealEnrollment = true;
            editor.Status = "current-selection-status";
        }
        finally { release.TrySetResult(); await original; }
        Assert.Same(returnToA ? selected.A : selected.B, editor.Connector);
        Assert.Empty(editor.Observations); Assert.Empty(editor.EquipmentCapabilities); Assert.Null(editor.EquipmentCapability);
        Assert.Equal("current-selection-token", editor.EnrollmentToken); Assert.True(editor.RevealEnrollment); Assert.False(review.IsOpen);
        Assert.Equal("current-selection-status", editor.Status);
        Assert.Equal(1, calls); Assert.NotNull(editor.LastConnectorOperation!.ActualReturnedValue);
        Assert.Same(original, editor.LastConnectorOperation.ActualFullTask);
    }

    [AvaloniaTheory]
    [InlineData("observations")]
    [InlineData("capabilities")]
    [InlineData("prepare-command")]
    [InlineData("enrollment")]
    public async Task AssistantConnectorBusyCallbackCannotRetargetTheOriginalRequest(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); var calls = 0; var changed = false;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(ConnectorSelectionReply(kind, selected.B, session.CurrentProfile!.Id)); };
        editor.PropertyChanged += (_, args) =>
        {
            if (changed || args.PropertyName != nameof(editor.IsBusy) || !editor.IsBusy) return;
            changed = true; editor.Connector = selected.B; editor.Connector = selected.A;
        };
        await InvokeConnectorSelection(editor, kind);
        Assert.True(changed); Assert.Equal(0, calls); Assert.Same(selected.A, editor.LastConnectorOperation!.Connector);
        Assert.Null(editor.LastConnectorOperation.OriginalRequestTask); Assert.Null(editor.LastConnectorOperation.ActualReturnedValue);
        Assert.Empty(editor.EnrollmentToken); Assert.False(review.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData("enrollment", false)] [InlineData("enrollment", true)]
    [InlineData("prepare-command", false)] [InlineData("prepare-command", true)]
    public async Task AssistantConnectorActorChangeCannotSendOrPublishOldWork(string kind, bool afterSend)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); var profile = session.CurrentProfile!;
        var entered = PresentationSignal(); var release = PresentationSignal(); var calls = 0; var changed = false;
        gateway.Route = async (_, _) => { calls++; entered.TrySetResult(); await release.Task; return ConnectorSelectionReply(kind, selected.A, profile.Id); };
        void ChangeActor()
        { session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile; editor.Connector = selected.B; editor.EnrollmentToken = "new-actor-token"; }
        if (!afterSend) editor.PropertyChanged += (_, args) =>
        { if (!changed && args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) { changed = true; ChangeActor(); } };
        var original = InvokeConnectorSelection(editor, kind);
        try { if (afterSend) { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); ChangeActor(); } }
        finally { release.TrySetResult(); await original; }
        Assert.Equal(afterSend ? 1 : 0, calls); Assert.Same(selected.B, editor.Connector);
        Assert.Equal("new-actor-token", editor.EnrollmentToken); Assert.False(review.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssistantEnrollmentHideCommitsSecretAndMaskBeforeObserversAndInvalidatesPendingReturn(bool throwingObserver)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); editor.EnrollmentToken = "previous-token"; editor.RevealEnrollment = true;
        var entered = PresentationSignal(); var release = PresentationSignal(); var calls = 0;
        gateway.Route = async (_, _) => { calls++; entered.TrySetResult(); await release.Task; return ConnectorSelectionReply("enrollment", selected.A, session.CurrentProfile!.Id); };
        var original = editor.PrepareEnrollmentCommand.ExecuteAsync(null); var first = new InvalidOperationException("Secret observer failed"); var status = editor.Status;
        var changed = new List<string>();
        PropertyChangedEventHandler observer = (_, args) =>
        {
            if (args.PropertyName is not (nameof(editor.EnrollmentToken) or nameof(editor.RevealEnrollment) or nameof(editor.EnrollmentMask))) return;
            changed.Add(args.PropertyName!); Assert.Empty(editor.EnrollmentToken); Assert.False(editor.RevealEnrollment); Assert.Equal('●', editor.EnrollmentMask);
            if (throwingObserver && args.PropertyName == nameof(editor.EnrollmentToken)) throw first;
        };
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            editor.PropertyChanged += observer;
            if (throwingObserver) Assert.Same(first, Assert.Throws<InvalidOperationException>(editor.HideEnrollment));
            else editor.HideEnrollment();
            Assert.Equal(new[] { nameof(editor.EnrollmentToken), nameof(editor.RevealEnrollment), nameof(editor.EnrollmentMask) }, changed);
        }
        finally { editor.PropertyChanged -= observer; release.TrySetResult(); await original; }
        Assert.Empty(editor.EnrollmentToken); Assert.False(editor.RevealEnrollment); Assert.Equal(1, calls);
        Assert.IsType<EdgeEnrollmentDto>(editor.LastConnectorOperation!.ActualReturnedValue);
        Assert.Equal(status, editor.Status);
        Assert.DoesNotContain("token-A", editor.Status); Assert.DoesNotContain("previous-token", editor.CaptureDraft().ToJsonString());
    }

    [AvaloniaTheory]
    [InlineData("observations")]
    [InlineData("prepare-command")]
    [InlineData("enrollment")]
    public async Task AssistantConnectorMismatchedResponseIsRetainedButCannotPublish(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); var calls = 0;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(ConnectorSelectionReply(kind, selected.B, session.CurrentProfile!.Id)); };
        await InvokeConnectorSelection(editor, kind);
        Assert.Equal(1, calls); Assert.NotNull(editor.LastConnectorOperation!.ActualReturnedValue);
        Assert.IsType<InvalidDataException>(editor.LastConnectorOperation.FirstFailure);
        Assert.Single(editor.Observations); Assert.Same(selected.Observation, editor.Observations[0]);
        Assert.Empty(editor.EnrollmentToken); Assert.False(review.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData("observations")]
    [InlineData("capabilities")]
    [InlineData("enrollment")]
    public async Task AssistantConnectorBorrowedPublicationCannotResumeOverAnotherSelection(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); var changed = false; var calls = 0;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(ConnectorSelectionReply(kind, selected.A, session.CurrentProfile!.Id)); };
        void SelectB()
        {
            if (changed) return; changed = true; editor.Connector = selected.B;
            editor.Observations.Add(selected.Observation with { ConnectorId = selected.B.Id });
            editor.EquipmentCapabilities.Add(ConnectorSelectionTool("new selection"));
            editor.EquipmentCapability = editor.EquipmentCapabilities[0]; editor.EnrollmentToken = "new-token"; editor.RevealEnrollment = true; editor.Status = "new-selection-status";
        }
        NotifyCollectionChangedEventHandler collection = (_, args) => { if (args.Action == NotifyCollectionChangedAction.Add) SelectB(); };
        PropertyChangedEventHandler property = (_, args) => { if (args.PropertyName == nameof(editor.EnrollmentToken)) SelectB(); };
        if (kind == "observations") editor.Observations.CollectionChanged += collection;
        if (kind == "capabilities") editor.EquipmentCapabilities.CollectionChanged += collection;
        if (kind == "enrollment") editor.PropertyChanged += property;
        try { await InvokeConnectorSelection(editor, kind); }
        finally { editor.Observations.CollectionChanged -= collection; editor.EquipmentCapabilities.CollectionChanged -= collection; editor.PropertyChanged -= property; }
        Assert.True(changed); Assert.Same(selected.B, editor.Connector); Assert.Equal(1, calls);
        Assert.Single(editor.Observations); Assert.Equal(selected.B.Id, editor.Observations[0].ConnectorId);
        Assert.Single(editor.EquipmentCapabilities); Assert.Equal("new selection", editor.EquipmentCapability!.Name);
        Assert.Equal("new-token", editor.EnrollmentToken); Assert.True(editor.RevealEnrollment);
        Assert.Equal("new-selection-status", editor.Status);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssistantEquipmentInputChangeDoesNotRetargetOrPresentAnOldPreparation(bool afterSend)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); var entered = PresentationSignal(); var release = PresentationSignal(); var calls = 0; EquipmentCommandInput? sent = null;
        gateway.Route = async (request, ct) =>
        { calls++; sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.EquipmentCommandInput); entered.TrySetResult(); await release.Task; return ConnectorSelectionReply("prepare-command", selected.A, session.CurrentProfile!.Id); };
        if (!afterSend) editor.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) editor.EquipmentOn = false; };
        var original = editor.PrepareEquipmentCommandCommand.ExecuteAsync(null);
        try { if (afterSend) { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); editor.EquipmentOn = false; } }
        finally { release.TrySetResult(); await original; }
        Assert.Equal(afterSend ? 1 : 0, calls); Assert.False(editor.EquipmentOn); Assert.False(review.IsOpen);
        Assert.Equal(1, editor.LastConnectorOperation!.Input!.Arguments.GetProperty("value").GetInt32());
        if (afterSend) Assert.Equal(1, sent!.Arguments.GetProperty("value").GetInt32());
    }

    [AvaloniaFact]
    public async Task AssistantConnectorChangingObserverCannotOverwriteItsReplacementSelection()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); var replacement = selected.B with { Id = Guid.NewGuid(), DisplayName = "Replacement" }; var changed = false;
        editor.PropertyChanging += (_, args) =>
        { if (!changed && args.PropertyName == nameof(editor.Connector)) { changed = true; editor.Connector = replacement; editor.EnrollmentToken = "replacement-token"; } };
        editor.Connector = selected.B;
        Assert.True(changed); Assert.Same(replacement, editor.Connector); Assert.Equal("replacement-token", editor.EnrollmentToken);
        Assert.Null(editor.LastConnectorOperation);
    }

    [AvaloniaTheory]
    [InlineData("prepare-command")]
    [InlineData("enrollment")]
    public async Task AssistantConnectorEffectPreparationStillRequiresOperatorPermission(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        _ = ConnectorSelectionFixture(editor); var calls = 0;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)); };
        await InvokeConnectorSelection(editor, kind);
        Assert.Equal(0, calls); Assert.Empty(editor.EnrollmentToken); Assert.False(review.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData("pending")]
    [InlineData("clear")]
    [InlineData("add")]
    [InlineData("property")]
    public async Task AssistantCapabilityPublicationPreservesALaterSameConnectorChoice(string phase)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        // Browsing capabilities does not require adult equipment-control authority.
        Assert.False(session.Policy.CanControlEquipment);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); var entered = PresentationSignal(); var release = PresentationSignal();
        var calls = 0; var changed = false; var staleDerivedNotifications = 0; var laterPublished = false;
        ToolDescriptor later = ConnectorSelectionTool("later choice");
        gateway.Route = async (_, _) => { calls++; entered.TrySetResult(); await release.Task; return ConnectorSelectionReply("capabilities", selected.A, session.CurrentProfile!.Id); };
        void SelectLater()
        {
            if (changed) return; changed = true;
            if (phase is "add" or "property") later = editor.EquipmentCapabilities[1];
            editor.EquipmentCapability = later; laterPublished = true;
        }
        NotifyCollectionChangedEventHandler collection = (_, args) =>
        {
            if (phase == "clear" && args.Action == NotifyCollectionChangedAction.Reset
                || phase == "add" && args.Action == NotifyCollectionChangedAction.Add && editor.EquipmentCapabilities.Count == 2)
                SelectLater();
        };
        PropertyChangedEventHandler property = (_, args) =>
        {
            if (phase != "property") return;
            if (!changed && args.PropertyName == nameof(editor.EquipmentCapability)) SelectLater();
            else if (laterPublished && args.PropertyName is nameof(editor.IsHomeAssistant) or nameof(editor.IsMqtt)) staleDerivedNotifications++;
        };
        editor.EquipmentCapabilities.CollectionChanged += collection; editor.PropertyChanged += property;
        var original = editor.LoadEquipmentCapabilitiesCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (phase == "pending") SelectLater();
        }
        finally
        {
            release.TrySetResult();
            try { await original; }
            finally { editor.EquipmentCapabilities.CollectionChanged -= collection; editor.PropertyChanged -= property; }
        }
        Assert.True(changed); Assert.Equal(1, calls); Assert.Same(selected.A, editor.Connector);
        Assert.Same(later, editor.EquipmentCapability); Assert.Equal(0, staleDerivedNotifications);
        Assert.Same(original, editor.LastConnectorOperation!.ActualFullTask); Assert.NotNull(editor.LastConnectorOperation.ActualReturnedValue);
        Assert.False(editor.IsBusy); Assert.False(review.IsOpen);
    }

    [AvaloniaFact]
    public async Task AssistantConnectorSetupFailureRetainsTheOriginalFaultedTaskWithoutSending()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        _ = ConnectorSelectionFixture(editor); var calls = 0; var first = new InvalidOperationException("Busy observer failed");
        gateway.Route = (_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)); };
        PropertyChangedEventHandler observer = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) throw first; };
        editor.PropertyChanged += observer;
        var original = editor.LoadEquipmentCapabilitiesCommand.ExecuteAsync(null);
        try
        {
            var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => original.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Same(first, actual); Assert.Same(original, editor.LastConnectorOperation!.ActualFullTask);
            Assert.True(original.IsFaulted); Assert.Null(editor.LastConnectorOperation.OriginalRequestTask);
            Assert.Null(editor.LastConnectorOperation.ActualReturnedValue); Assert.Equal(0, calls);
        }
        finally { editor.PropertyChanged -= observer; }
    }

    [AvaloniaTheory]
    [InlineData("changing")]
    [InlineData("reset")]
    [InlineData("disposed")]
    [InlineData("stopping")]
    public async Task AssistantConnectorRetirementCannotResumeSelectionOrPreventPrivateClearing(string phase)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var selected = ConnectorSelectionFixture(editor); editor.EnrollmentToken = "old-token"; editor.RevealEnrollment = true;
        var disposed = false; var lateProperties = 0;
        PropertyChangingEventHandler changing = (_, args) =>
        { if (phase == "changing" && args.PropertyName == nameof(editor.Connector)) { editor.Dispose(); disposed = true; } };
        NotifyCollectionChangedEventHandler collection = (_, args) =>
        { if (phase == "reset" && !disposed && args.Action == NotifyCollectionChangedAction.Reset) { editor.Dispose(); disposed = true; } };
        PropertyChangedEventHandler property = (_, _) => { if (disposed) lateProperties++; };
        editor.PropertyChanging += changing; editor.EquipmentCapabilities.CollectionChanged += collection; editor.PropertyChanged += property;
        try
        {
            if (phase == "disposed") { editor.Dispose(); disposed = true; }
            if (phase == "stopping") editor.SealInteractiveAdmission();
            editor.Connector = selected.B;
            Assert.Same(phase == "reset" ? selected.B : selected.A, editor.Connector);
            if (phase is "changing" or "reset") Assert.Equal(0, lateProperties);
            // Clear remains valid after logical stopping or actual CTS disposal; a
            // reentrant observer cannot reintroduce a non-null selected resource.
            editor.PropertyChanging -= changing; editor.EquipmentCapabilities.CollectionChanged -= collection;
            PropertyChangedEventHandler reselection = (_, _) => editor.Connector = selected.B;
            editor.PropertyChanged += reselection;
            try { editor.Connector = null; }
            finally { editor.PropertyChanged -= reselection; }
            Assert.Null(editor.Connector); Assert.Null(editor.EquipmentCapability); Assert.Null(editor.Observation);
            Assert.Empty(editor.EquipmentCapabilities); Assert.Empty(editor.Observations);
            Assert.Empty(editor.EnrollmentToken); Assert.False(editor.RevealEnrollment);
            Assert.Null(editor.LastConnectorOperation); Assert.False(review.IsOpen);
        }
        finally
        {
            editor.PropertyChanging -= changing; editor.EquipmentCapabilities.CollectionChanged -= collection; editor.PropertyChanged -= property;
        }
    }

    private sealed record ConnectorSelectionState(ConnectorInstance A, ConnectorInstance B, ObservationDto Observation);
    private static ConnectorSelectionState ConnectorSelectionFixture(ConnectedAssistantViewModel editor)
    {
        var owner = editor.Session.CurrentProfile!.Id;
        var a = new ConnectorInstance(Guid.NewGuid(), owner, "mqtt", "A", "active", ["mqtt.command"]) { Revision = 1 };
        var b = new ConnectorInstance(Guid.NewGuid(), owner, "mqtt", "B", "active", ["mqtt.command"]) { Revision = 2 };
        var observation = new ObservationDto(Guid.NewGuid(), a.Id, "switch.original", "switch", 0, "state", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "reference", "none", 7);
        editor.Connectors.Add(a); editor.Connectors.Add(b); editor.Connector = a;
        editor.Observations.Add(observation); editor.Observation = observation;
        var tool = ConnectorSelectionTool("original"); editor.EquipmentCapabilities.Add(tool); editor.EquipmentCapability = tool; editor.EquipmentOn = true;
        return new(a, b, observation);
    }
    private static ToolDescriptor ConnectorSelectionTool(string name)
    {
        using var schema = JsonDocument.Parse("{}");
        return new("mqtt.command", "1", name, "Synthetic registered command", "equipment-control", schema.RootElement.Clone(), true, null);
    }
    private static string ConnectorSelectionPath(string kind, Guid id) => $"/api/v1/app-services/integrations/{id:D}/" + (kind switch
    { "observations" => "observations", "capabilities" => "capabilities", "prepare-command" => "commands/prepare", "enrollment" => "enrollment", _ => throw new ArgumentException(nameof(kind)) });
    private static Task InvokeConnectorSelection(ConnectedAssistantViewModel editor, string kind) => kind switch
    {
        "observations" => editor.LoadObservationsCommand.ExecuteAsync(null),
        "capabilities" => editor.LoadEquipmentCapabilitiesCommand.ExecuteAsync(null),
        "prepare-command" => editor.PrepareEquipmentCommandCommand.ExecuteAsync(null),
        "enrollment" => editor.PrepareEnrollmentCommand.ExecuteAsync(null),
        _ => throw new ArgumentException(nameof(kind))
    };
    private static HttpResponseMessage ConnectorSelectionReply(string kind, ConnectorInstance connector, Guid profile)
    {
        if (kind == "enrollment") return PresentationJson(new EdgeEnrollmentDto(connector.Id, "token-" + connector.DisplayName, DateTimeOffset.UtcNow.AddMinutes(5)), PlatformJsonContext.Default.EdgeEnrollmentDto);
        if (kind == "capabilities") return PresentationJson(new[] { ConnectorSelectionTool("first"), ConnectorSelectionTool("second") }, PlatformJsonContext.Default.ToolDescriptorArray);
        if (kind == "observations") return PresentationJson(new Page<ObservationDto>([
            new(Guid.NewGuid(), connector.Id, "switch.first", "switch", 0, "state", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "reference", "none", 8),
            new(Guid.NewGuid(), connector.Id, "switch.second", "switch", 1, "state", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "reference", "none", 9)], null, 2), PlatformJsonContext.Default.ObservationPage);
        using var arguments = JsonDocument.Parse("{}");
        return PresentationJson(new PreparedActionDto { Id = Guid.NewGuid(), CapabilityId = "integration.command", OwnerProfileId = profile,
            ResourceId = connector.Id, ResourceRevision = connector.Revision, Summary = "Synthetic review for " + connector.DisplayName,
            Arguments = arguments.RootElement.Clone(), PayloadSha256 = new string('A', 64), ApprovalToken = new string('B', 64), ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, PlatformJsonContext.Default.PreparedActionDto);
    }
}
