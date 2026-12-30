// SPDX-License-Identifier: MPL-2.0
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Windows.Input;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Workspace;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Recovery;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Workspace;

/// <summary>Real public reset commands and ListBox bindings with synthetic managed service Tasks; no production database/keychain/device/app activation.</summary>
public sealed class LocalWorkspaceResetTests
{
    // 0=NewProject, 1=NewEntry, 2=DiscardProject, 3=DiscardEntry.
    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task CurrentResetPublishesItsCompleteRawTupleAndOnlyItsIntendedDetailRoots(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind); var projects = h.Vm.Projects; var entries = h.Vm.Entries; var attachments = h.Vm.Attachments;
            h.Reset(kind); Assert.Null(h.Vm.FormCaptureFailure); Assert.False(h.Vm.FormRecovery.HasCurrentCheckpoint);
            var raw = ReadRaw(h.Vm);
            Assert.Equal((h.Vm.ProjectTitle, h.Vm.ProjectDescription, h.Vm.EntryTitle, h.Vm.EntryBody, h.Vm.EntryKind, h.Vm.IsCompleted),
                (raw.ProjectTitle, raw.ProjectDescription, raw.EntryTitle, raw.EntryBody, raw.EntryKind, raw.IsCompleted));
            Assert.Same(projects, h.Vm.Projects); Assert.Equal(2, projects.Count);
            if (kind == 0)
            {
                Assert.Null(h.Vm.CurrentProject); Assert.Null(h.Vm.ProjectChoice); Assert.Null(raw.CurrentProjectId);
                Assert.Null(raw.EditingProjectId); Assert.Null(raw.EditingEntryId);
                Assert.Equal(("", "", "", "", WorkspaceEntryKind.Note, false),
                    (h.Vm.ProjectTitle, h.Vm.ProjectDescription, h.Vm.EntryTitle, h.Vm.EntryBody, h.Vm.EntryKind, h.Vm.IsCompleted));
                Assert.NotSame(entries, h.Vm.Entries); Assert.Empty(h.Vm.Entries);
            }
            else Assert.Same(entries, h.Vm.Entries);
            if (kind is 0 or 1)
            {
                Assert.NotSame(attachments, h.Vm.Attachments); Assert.Empty(h.Vm.Attachments); Assert.Null(h.Vm.AttachmentChoice);
                Assert.Null(raw.EditingEntryId); Assert.False(h.Vm.HasSavedEntry); Assert.True(h.Vm.CanChooseKind);
                Assert.False(h.Vm.HasEntryDraft);
            }
            else Assert.Same(attachments, h.Vm.Attachments);
            if (kind == 1)
            {
                Assert.Same(h.Store.ProjectA, h.Vm.CurrentProject); Assert.Same(h.Store.EntryA, h.Vm.EntryChoice);
                Assert.Equal(h.Store.ProjectA.Id, raw.CurrentProjectId); Assert.Equal(h.Store.ProjectA.Id, raw.EditingProjectId);
            }
            if (kind == 2)
            { Assert.Equal((h.Store.ProjectA.Title, h.Store.ProjectA.Description), (h.Vm.ProjectTitle, h.Vm.ProjectDescription)); Assert.False(h.Vm.HasProjectDraft); }
            if (kind == 3)
            {
                Assert.Equal((h.Store.EntryA.Title, h.Store.EntryA.Body, h.Store.EntryA.Kind, h.Store.EntryA.IsCompleted),
                    (h.Vm.EntryTitle, h.Vm.EntryBody, h.Vm.EntryKind, h.Vm.IsCompleted)); Assert.False(h.Vm.HasEntryDraft);
            }
            Assert.Equal(0, h.Store.Saves); Assert.Equal(0, h.Store.Deletes);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0, true)] [InlineData(0, false)] [InlineData(1, true)] [InlineData(1, false)]
    [InlineData(2, true)] [InlineData(2, false)] [InlineData(3, true)] [InlineData(3, false)]
    public async Task ChangingOrChangedLaterRawTupleAndFeedbackSurviveTheOldReset(int kind, bool changing)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind); object? later = null; var fired = false;
            h.Watch(h.FirstProperty(kind), changing, () =>
            {
                if (fired) return; fired = true;
                h.Vm.ProjectDescription = "Later project C"; h.Vm.EntryBody = "Later body C";
                h.Vm.EntryKind = WorkspaceEntryKind.Observation; h.Vm.Message = "Later feedback C";
                later = InputStamp(h.Vm);
            });
            h.Reset(kind); Assert.True(fired); Assert.Same(later, InputStamp(h.Vm));
            Assert.Equal("Later project C", h.Vm.ProjectDescription); Assert.Equal("Later body C", h.Vm.EntryBody);
            Assert.Equal(WorkspaceEntryKind.Observation, h.Vm.EntryKind); Assert.Equal("Later feedback C", h.Vm.Message);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0, false)] [InlineData(1, false)] [InlineData(2, false)] [InlineData(3, false)]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)] [InlineData(3, true)]
    public async Task RawOrOwnerContextABACannotCertifyTheEarlierReset(int kind, bool context)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind); var fired = false; object? later = null; object? live = null;
            h.Watch(h.FirstProperty(kind), true, () =>
            {
                if (fired) return; fired = true;
                if (context) { var a = h.Vm.CurrentProject; h.Vm.CurrentProject = h.Store.ProjectB; h.Vm.CurrentProject = a; }
                else { var a = h.Vm.EntryBody; h.Vm.EntryBody = "Intermediate B"; h.Vm.EntryBody = a; }
                later = InputStamp(h.Vm); live = Live(h.Vm);
            });
            h.Reset(kind); Assert.True(fired); Assert.Same(later, InputStamp(h.Vm));
            Assert.Equal(live, Live(h.Vm));
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task DerivedFeedbackAndNestedResetRemainOwnedByTheActualLaterInvocation(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind); var fired = false; object? later = null;
            var property = kind == 0 ? nameof(h.Vm.HasCurrentProject) : kind == 1 ? nameof(h.Vm.HasEntryDraft)
                : kind == 2 ? nameof(h.Vm.HasProjectDraft) : nameof(h.Vm.HasEntryDraft);
            h.Watch(property, false, () =>
            {
                if (fired) return; fired = true;
                // The nested public action owns the later editor even when the requested values coincide.
                h.Vm.DiscardEntryCommand.Execute(null); h.Vm.EntryBody = "Nested reset C"; h.Vm.Message = "Nested owner feedback";
                later = InputStamp(h.Vm);
            });
            h.Reset(kind); Assert.True(fired); Assert.Same(later, InputStamp(h.Vm));
            Assert.Equal("Nested reset C", h.Vm.EntryBody); Assert.Equal("Nested owner feedback", h.Vm.Message);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task FeedbackOnlyCallbackDoesNotGetReplacedByAnOlderRestoredMessage(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind); var fired = false;
            h.Watch(h.FirstProperty(kind), false, () => { if (fired) return; fired = true; h.Vm.Message = "New feedback only"; });
            h.Reset(kind); Assert.True(fired); Assert.Equal("New feedback only", h.Vm.Message);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(2, false)] [InlineData(2, true)] [InlineData(3, false)] [InlineData(3, true)]
    public async Task RealEditorTextBoxesReadTheCommittedTupleBeforeFeedbackOrOneLaterRawEditRetiresDiscard(int kind, bool rawEdit)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind);
            var title = h.BoundText(kind == 2 ? nameof(h.Vm.ProjectTitle) : nameof(h.Vm.EntryTitle), false);
            var detail = h.BoundText(kind == 2 ? nameof(h.Vm.ProjectDescription) : nameof(h.Vm.EntryBody), true);
            Assert.Equal(kind == 2 ? "Draft project" : "Draft entry", title.Text);
            Assert.Equal(kind == 2 ? "Draft details" : "Draft body", detail.Text);
            var fired = false; object? later = null;
            h.Watch(kind == 2 ? nameof(h.Vm.HasProjectDraft) : nameof(h.Vm.HasEntryDraft), false, () =>
            {
                if (fired) return; fired = true;
                // The old first derived notice preceded both fields' named binding notifications.
                // Change only one field so its own notification cannot mask stale title text.
                if (rawEdit) { detail.Text = "Later detail C"; Settle(); }
                else h.Vm.Message = "Later feedback only";
                later = InputStamp(h.Vm);
            });
            h.Reset(kind); Settle(); Assert.True(fired); Assert.Same(later, InputStamp(h.Vm));
            var currentTitle = kind == 2 ? h.Vm.ProjectTitle : h.Vm.EntryTitle;
            var currentDetail = kind == 2 ? h.Vm.ProjectDescription : h.Vm.EntryBody;
            Assert.Equal(kind == 2 ? h.Store.ProjectA.Title : h.Store.EntryA.Title, currentTitle);
            Assert.Equal(rawEdit ? "Later detail C" : kind == 2 ? h.Store.ProjectA.Description : h.Store.EntryA.Body, currentDetail);
            Assert.Equal(currentTitle, title.Text); Assert.Equal(currentDetail, detail.Text);
            if (!rawEdit) Assert.Equal("Later feedback only", h.Vm.Message);
            Assert.Equal(0, h.Store.Saves); Assert.Equal(0, h.Store.Deletes);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)]
    public async Task RealBoundListsAcceptOwnedNullAndOldAliasesCannotResetTheNewDetailRoots(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            var entries = h.Vm.Entries; var attachments = h.Vm.Attachments; var projects = h.Vm.Projects;
            var entryEvents = 0; var attachmentEvents = 0;
            NotifyCollectionChangedEventHandler entryHandler = (_, _) => entryEvents++;
            NotifyCollectionChangedEventHandler attachmentHandler = (_, _) => attachmentEvents++;
            entries.CollectionChanged += entryHandler; attachments.CollectionChanged += attachmentHandler;
            h.Detach.Add(() => entries.CollectionChanged -= entryHandler); h.Detach.Add(() => attachments.CollectionChanged -= attachmentHandler);
            var entryList = h.BoundList(false); var attachmentList = h.BoundList(true);
            Assert.Same(h.Store.EntryA, entryList.SelectedItem); Assert.Same(h.Store.AttachmentA, attachmentList.SelectedItem);
            h.Reset(kind); Settle();
            Assert.Same(projects, h.Vm.Projects); Assert.Equal(0, entryEvents); Assert.Equal(0, attachmentEvents);
            Assert.Equal(2, entries.Count); Assert.Equal(2, attachments.Count);
            Assert.Same(h.Vm.Entries, entryList.ItemsSource); Assert.Same(h.Vm.Attachments, attachmentList.ItemsSource);
            Assert.Null(attachmentList.SelectedItem); Assert.Null(h.Vm.AttachmentChoice); Assert.Empty(h.Vm.Attachments);
            if (kind == 0) { Assert.Null(entryList.SelectedItem); Assert.Null(h.Vm.EntryChoice); Assert.Empty(h.Vm.Entries); }
            else { Assert.Same(entries, h.Vm.Entries); Assert.Same(h.Store.EntryA, entryList.SelectedItem); }
            attachments.Clear(); attachments.Add(h.Store.AttachmentB);
            if (kind == 0) { entries.Clear(); entries.Add(h.Store.EntryB); Assert.Empty(h.Vm.Entries); }
            Assert.Empty(h.Vm.Attachments); Assert.Null(attachmentList.SelectedItem);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0, false, false)] [InlineData(0, false, true)]
    [InlineData(0, true, false)] [InlineData(0, true, true)]
    [InlineData(1, true, false)] [InlineData(1, true, true)]
    public async Task RealListSelectionBOrABADuringHandoverRetiresOnlyTheOlderReset(int kind, bool attachment, bool aba)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            var list = h.BoundList(attachment); var fired = false; object? later = null; object? live = null;
            var originalRoot = list.ItemsSource;
            h.Watch(attachment ? nameof(h.Vm.Attachments) : nameof(h.Vm.Entries), true, () =>
            {
                if (fired) return; fired = true;
                list.SelectedItem = attachment ? h.Store.AttachmentB : h.Store.EntryB;
                if (aba) list.SelectedItem = null; // Real later choice then equality-null must not impersonate owned null.
                later = InputStamp(h.Vm); live = Live(h.Vm);
            });
            h.Reset(kind); Settle(); Assert.True(fired); Assert.Same(later, InputStamp(h.Vm));
            Assert.Equal(live, Live(h.Vm)); Assert.Same(originalRoot, list.ItemsSource);
            if (aba) { Assert.Null(list.SelectedItem); Assert.Null(attachment ? (object?)h.Vm.AttachmentChoice : h.Vm.EntryChoice); }
            else Assert.Same(attachment ? (object)h.Store.AttachmentB : h.Store.EntryB, list.SelectedItem);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task CurrentBoundCollectionContentABARetiresNewEntryWithoutRawOrSelectionChanges()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            var list = h.BoundList(true); var root = h.Vm.Attachments; var input = InputStamp(h.Vm); var live = Live(h.Vm);
            var temporary = h.Store.AttachmentB with { Id = Guid.NewGuid(), FileName = "Temporary C.txt" }; var fired = false;
            h.Watch(nameof(h.Vm.EntryTitle), true, () =>
            {
                if (fired) return; fired = true;
                root.Add(temporary); Assert.True(root.Remove(temporary));
                Assert.Equal(new[] { h.Store.AttachmentA, h.Store.AttachmentB }, root);
                Assert.Same(input, InputStamp(h.Vm)); Assert.Equal(live, Live(h.Vm));
            });
            h.Reset(1); Settle(); Assert.True(fired); Assert.Same(root, h.Vm.Attachments); Assert.Same(root, list.ItemsSource);
            Assert.Same(input, InputStamp(h.Vm)); Assert.Equal(live, Live(h.Vm)); Assert.Same(h.Store.AttachmentA, list.SelectedItem);
            Assert.Equal(new[] { h.Store.AttachmentA, h.Store.AttachmentB }, root);
            var savedTailNotices = 0; h.Watch(nameof(h.Vm.HasSavedEntry), false, () => savedTailNotices++);
            var retiredAliasMutated = false;
            h.Watch(nameof(h.Vm.Attachments), false, () =>
            {
                if (retiredAliasMutated) return; retiredAliasMutated = true;
                Assert.NotSame(root, h.Vm.Attachments);
                root.Add(temporary); Assert.True(root.Remove(temporary)); // Only the retired alias changes.
            });
            h.Reset(1); Settle(); Assert.True(retiredAliasMutated); Assert.Equal(1, savedTailNotices);
            Assert.NotSame(root, h.Vm.Attachments); Assert.Empty(h.Vm.Attachments); Assert.Null(list.SelectedItem);
            var newRootMutated = false; object? committed = null;
            h.Watch(nameof(h.Vm.Attachments), false, () =>
            {
                if (newRootMutated) return; newRootMutated = true;
                var current = h.Vm.Attachments; committed = InputStamp(h.Vm);
                current.Add(temporary); Assert.True(current.Remove(temporary)); // Identical empty contents, genuinely newer current owner.
            });
            h.Reset(1); Settle(); Assert.True(newRootMutated); Assert.Equal(1, savedTailNotices);
            Assert.Same(committed, InputStamp(h.Vm)); Assert.Empty(h.Vm.Attachments); Assert.Same(h.Vm.Attachments, list.ItemsSource);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(2)] [InlineData(3)]
    public async Task EqualDiscardSuppressesRawFieldNotificationsAndCanRecoverOversizedLiveRaw(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            var fields = new HashSet<string> { nameof(h.Vm.ProjectTitle), nameof(h.Vm.ProjectDescription), nameof(h.Vm.EntryTitle),
                nameof(h.Vm.EntryBody), nameof(h.Vm.EntryKind), nameof(h.Vm.IsCompleted) }; var changed = 0;
            PropertyChangedEventHandler listener = (_, e) => { if (e.PropertyName is { } p && fields.Contains(p)) changed++; };
            h.Vm.PropertyChanged += listener; h.Detach.Add(() => h.Vm.PropertyChanged -= listener);
            var equalInput = InputStamp(h.Vm);
            h.Reset(kind); Assert.Equal(0, changed); Assert.Same(equalInput, InputStamp(h.Vm));
            var oversized = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1);
            if (kind == 2) h.Vm.ProjectTitle = oversized; else h.Vm.EntryTitle = oversized;
            var original = h.Vm.FormCaptureFailure; Assert.NotNull(original); h.Reset(kind);
            Assert.Null(h.Vm.FormCaptureFailure); Assert.Same(original, h.Vm.FirstFormCaptureFailure);
            Assert.Equal(kind == 2 ? h.Store.ProjectA.Title : h.Store.EntryA.Title, kind == 2 ? h.Vm.ProjectTitle : h.Vm.EntryTitle);
            Assert.False(kind == 2 ? h.Vm.HasProjectDraft : h.Vm.HasEntryDraft);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(2)] [InlineData(3)]
    public async Task DiscardPreparesBothInvalidFieldsTogetherButRefusesAnInvalidUntouchedSibling(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            var invalid = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1);
            if (kind == 2) h.Vm.ProjectTitle = invalid; else h.Vm.EntryTitle = invalid;
            var original = h.Vm.FirstFormCaptureFailure; Assert.NotNull(original);
            if (kind == 2) h.Vm.ProjectDescription = invalid; else h.Vm.EntryBody = invalid;
            Assert.NotNull(h.Vm.FormCaptureFailure); object? complete = null; var fired = false;
            h.Watch(kind == 2 ? nameof(h.Vm.ProjectTitle) : nameof(h.Vm.EntryTitle), false, () =>
            {
                if (fired) return; fired = true; complete = InputStamp(h.Vm);
                var intended = ReadRaw(h.Vm);
                Assert.Equal(kind == 2 ? h.Store.ProjectA.Title : h.Store.EntryA.Title,
                    kind == 2 ? intended.ProjectTitle : intended.EntryTitle);
                Assert.Equal(kind == 2 ? h.Store.ProjectA.Description : h.Store.EntryA.Body,
                    kind == 2 ? intended.ProjectDescription : intended.EntryBody);
            });
            h.Reset(kind); Assert.True(fired); Assert.Same(complete, InputStamp(h.Vm));
            Assert.Null(h.Vm.FormCaptureFailure); Assert.Same(original, h.Vm.FirstFormCaptureFailure);
            Assert.Equal(kind == 2 ? h.Store.ProjectA.Title : h.Store.EntryA.Title, kind == 2 ? h.Vm.ProjectTitle : h.Vm.EntryTitle);
            Assert.Equal(kind == 2 ? h.Store.ProjectA.Description : h.Store.EntryA.Body, kind == 2 ? h.Vm.ProjectDescription : h.Vm.EntryBody);
            Assert.False(kind == 2 ? h.Vm.HasProjectDraft : h.Vm.HasEntryDraft);
            // The command owns only one editor: it cannot hide an invalid sibling by capturing an empty substitute.
            if (kind == 2) { h.Vm.EntryBody = invalid; h.Vm.ProjectTitle = "New project draft"; }
            else { h.Vm.ProjectDescription = invalid; h.Vm.EntryTitle = "New entry draft"; }
            var live = Live(h.Vm); var prior = InputStamp(h.Vm);
            h.Reset(kind); Assert.Equal(live, Live(h.Vm)); Assert.Same(prior, InputStamp(h.Vm));
            Assert.NotNull(h.Vm.FormCaptureFailure); Assert.Same(original, h.Vm.FirstFormCaptureFailure);
            Assert.Equal(0, h.Store.Saves); Assert.Equal(0, h.Store.Deletes);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task ClosedCaptureRefusesBeforeBackingOrCollectionHandover(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind); var raw = InputStamp(h.Vm); var live = Live(h.Vm);
            var entries = h.Vm.Entries; var attachments = h.Vm.Attachments; h.Vm.FormRecovery.CloseInput();
            h.Reset(kind); Assert.Same(raw, InputStamp(h.Vm)); Assert.Equal(live, Live(h.Vm));
            Assert.Same(entries, h.Vm.Entries); Assert.Same(attachments, h.Vm.Attachments); Assert.NotNull(h.Vm.FormCaptureFailure);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0, 0)] [InlineData(1, 0)] [InlineData(2, 0)] [InlineData(3, 0)]
    [InlineData(0, 1)] [InlineData(1, 1)] [InlineData(2, 1)] [InlineData(3, 1)]
    [InlineData(0, 2)] [InlineData(1, 2)] [InlineData(2, 2)] [InlineData(3, 2)]
    public async Task RefusedLaterCaptureOrStopCannotBeBlessedByAnUnchangedOldSnapshot(int kind, int retirement)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind); var fired = false; object? later = null; object? live = null; string? invalid = null;
            h.Watch(h.FirstProperty(kind), true, () =>
            {
                if (fired) return; fired = true;
                if (retirement != 0)
                { if (retirement == 1) h.Vm.SealInteractiveAdmission(); else h.Vm.Dispose(); }
                else { invalid = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); h.Vm.EntryBody = invalid; Assert.NotNull(h.Vm.FormCaptureFailure); }
                later = InputStamp(h.Vm); live = Live(h.Vm);
            });
            h.Reset(kind); Assert.True(fired); Assert.Same(later, InputStamp(h.Vm));
            Assert.Equal(live, Live(h.Vm)); if (retirement == 0) Assert.Same(invalid, h.Vm.EntryBody);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)] [InlineData(3, true)]
    [InlineData(0, false)] [InlineData(1, false)] [InlineData(2, false)] [InlineData(3, false)]
    public async Task OriginalChangingOrChangedFailureIsNotReplacedOrConvertedToAStorageEffect(int kind, bool changing)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind); var failure = new InvalidOperationException("original reset observer"); var fired = false;
            var input = InputStamp(h.Vm); var live = Live(h.Vm); var entries = h.Vm.Entries; var attachments = h.Vm.Attachments;
            h.Watch(h.FirstProperty(kind), changing, () => { if (fired) return; fired = true; throw failure; });
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => h.Reset(kind))); Assert.True(fired);
            if (changing)
            { Assert.Same(input, InputStamp(h.Vm)); Assert.Equal(live, Live(h.Vm)); Assert.Same(entries, h.Vm.Entries); Assert.Same(attachments, h.Vm.Attachments); }
            Assert.Equal(0, h.Store.Saves); Assert.Equal(0, h.Store.Deletes); Assert.Null(h.Vm.LastSaveOperation); Assert.Null(h.Vm.LastDeleteOperation);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task NewerSaveAdmissionDuringResetKeepsItsOriginalArgumentsAndFullTasks(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind); h.Store.HoldSave = true; var fired = false; Task? actual = null;
            h.Watch(h.FirstProperty(kind), true, () =>
            {
                if (fired) return; fired = true;
                h.Vm.ProjectTitle = "Save owner B"; h.Vm.ProjectDescription = "Save owner details";
                actual = h.Vm.SaveProjectCommand.ExecuteAsync(null);
                if (h.Vm.LastSaveOperation is { } work) h.SaveWorks.Add(work);
            });
            h.Reset(kind); Assert.True(fired); await Wait(h.Store.SaveEntered.Task);
            var work = Assert.IsType<LocalWorkspaceViewModel.LocalSaveOperation>(h.Vm.LastSaveOperation);
            Assert.Equal("Save owner B", work.SubmittedValues!.ProjectTitle); Assert.Same(h.Store.LastSaveTask, work.OriginalServiceTask);
            Assert.NotNull(work.ActualFullTask); Assert.False(work.ActualFullTask!.IsCompleted); Assert.NotNull(actual);
            h.Vm.ProjectTitle = "After admitted save C"; var later = InputStamp(h.Vm);
            h.ReleaseAll(); await actual!; Assert.True(work.ReturnObserved); Assert.Equal(1, h.Store.Saves);
            Assert.Equal(later.InputVersion, InputStamp(h.Vm).InputVersion); Assert.Equal("After admitted save C", h.Vm.ProjectTitle);
            Assert.True(work.ActualServiceTask!.IsCompletedSuccessfully); Assert.Equal("Save owner B", h.Store.SavedTitle);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaFact]
    public async Task NewActualDeleteOwnerBeforeBusyRetiresResetWithoutAnyOtherInputMutation()
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(2); h.Store.HoldDelete = true;
            // Establish the confirmation before the reset, isolating admission from request/selection changes.
            h.Vm.RequestDeleteEntryCommand.Execute(null);
            var fired = false; Task? actual = null; object? receipt = null; object? live = null;
            LocalWorkspaceViewModel.LocalDeleteOperation? work = null;
            h.Watch(nameof(h.Vm.ProjectTitle), true, () =>
            {
                if (fired) return; fired = true; receipt = InputStamp(h.Vm); live = Live(h.Vm);
                Assert.False(h.Vm.IsBusy);
                actual = h.Vm.ConfirmDeleteEntryCommand.ExecuteAsync(null);
                work = Assert.IsType<LocalWorkspaceViewModel.LocalDeleteOperation>(h.Vm.LastDeleteOperation); h.DeleteWorks.Add(work);
                Assert.NotNull(work.ActualFullTask); Assert.NotNull(work.AdmissionTask); Assert.False(work.ActualFullTask!.IsCompleted);
                Assert.False(h.Vm.IsBusy); Assert.False(work.ServiceEntered); Assert.Null(work.WorkerTask);
                Assert.Same(receipt, InputStamp(h.Vm)); Assert.Equal(live, Live(h.Vm));
            });
            h.Reset(2);
            // These checks precede any yield/dispatcher pump and therefore cannot pass because of a later Busy callback.
            Assert.True(fired); Assert.False(h.Vm.IsBusy); Assert.Equal(live, Live(h.Vm)); Assert.Same(receipt, InputStamp(h.Vm));
            Assert.Equal("Draft project", h.Vm.ProjectTitle); Assert.True(h.Vm.HasProjectDraft);
            Assert.NotNull(actual); Assert.Same(actual, work!.ActualFullTask); Assert.Same(actual, work.AdmissionTask);
            await Wait(h.Store.DeleteEntered.Task); Assert.Equal(1, h.Store.Deletes); Assert.False(actual!.IsCompleted);
            h.ReleaseAll(); await actual;
            Assert.True(work.ReturnObserved); Assert.Same(h.Store.LastDeleteTask, work.UnderlyingServiceTask);
            Assert.True(work.WorkerTask!.IsCompletedSuccessfully); Assert.False(h.Vm.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task ResetCannotLoseAnAlreadyEnteredDeleteOrTurnItsKnownReturnIntoAnotherEffect(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Store.HoldDelete = true; h.Vm.RequestDeleteEntryCommand.Execute(null);
            var actual = h.Vm.ConfirmDeleteEntryCommand.ExecuteAsync(null); var work = h.Vm.LastDeleteOperation!; h.DeleteWorks.Add(work);
            await Wait(h.Store.DeleteEntered.Task);
            h.Prepare(kind); h.Reset(kind); h.Vm.EntryBody = "After reset C";
            var later = InputStamp(h.Vm);
            h.ReleaseAll(); await actual;
            Assert.True(work.ReturnObserved); Assert.True(work.ServiceEntered); Assert.Equal(1, h.Store.Deletes);
            Assert.Same(h.Store.LastDeleteTask, work.UnderlyingServiceTask); Assert.Same(actual, work.ActualFullTask);
            Assert.True(work.WorkerTask!.IsCompletedSuccessfully); Assert.Equal(later.InputVersion, InputStamp(h.Vm).InputVersion);
            Assert.Equal("After reset C", h.Vm.EntryBody); Assert.False(h.Vm.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task ActualNewPickerHolderDuringResetRetiresTheOlderPresentationWithoutSecondPick(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        try
        {
            h.Prepare(kind); h.Files.Hold = true; var fired = false; Task? actual = null; var live = Live(h.Vm);
            h.Watch(h.FirstProperty(kind), true, () =>
            {
                if (fired) return; fired = true; actual = h.Vm.AttachCommand.ExecuteAsync(null);
            });
            h.Reset(kind); Assert.True(fired); await Wait(h.Files.Entered.Task);
            var selected = h.Vm.SelectedInputWork; Assert.NotNull(selected); Assert.False(actual!.IsCompleted);
            Assert.Same(h.Files.Returned.Task, selected!.PickerTask); Assert.Equal(live, Live(h.Vm));
            h.ReleaseAll(); await actual; Assert.Same(selected, h.Vm.SelectedInputWork); Assert.Equal(1, h.Files.Picks);
            Assert.Equal(0, h.Store.AttachmentsAdded); Assert.True(selected.UseTask!.IsCompletedSuccessfully);
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    [AvaloniaTheory]
    [InlineData(2)] [InlineData(3)]
    public async Task ResetRejectsBookkeepingOnlyIssuedStampReplacementWithoutEditingRaw(int kind)
    {
        var h = await Host.OpenAsync(); Exception? first = null;
        FormRecoverySession<LocalWorkspaceRawForm>.CustodyFrame? captured = null;
        FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp? newer = null;
        var fired = false;
        try
        {
            h.Prepare(kind); var live = Live(h.Vm);
            h.Watch(h.FirstProperty(kind), true, () =>
            {
                if (fired) return; fired = true;
                var before = InputStamp(h.Vm);
                Assert.True(h.Vm.FormRecovery.TryAdmitSubmission(out var admission));
                h.Vm.FormRecovery.BeginReceiverConstruction(admission!);
                var reader = new object(); captured = h.Vm.FormRecovery.CaptureSubmission(admission!, reader);
                newer = InputStamp(h.Vm);
                Assert.Equal(before.InputVersion, newer.InputVersion); Assert.NotSame(before, newer);
            });
            h.Reset(kind);
            Assert.True(fired); Assert.NotNull(captured); Assert.Same(newer, InputStamp(h.Vm));
            Assert.Equal(live, Live(h.Vm)); Assert.Equal(0, h.Store.Saves); Assert.Equal(0, h.Store.Deletes);
            Assert.False(captured!.IsExplicitlyRetired); // No invented action/return/ACK for this real held bookkeeping prefix.
        }
        catch (Exception error) { first = error; }
        finally { await h.FinishAsync(first); }
    }

    private static object Live(LocalWorkspaceViewModel vm) => (vm.CurrentProject, vm.ProjectChoice, vm.EntryChoice, vm.AttachmentChoice,
        vm.ProjectTitle, vm.ProjectDescription, vm.EntryTitle, vm.EntryBody, vm.EntryKind, vm.IsCompleted);
    private static void Settle() => Dispatcher.UIThread.RunJobs();
    private static FormRecoverySession<LocalWorkspaceRawForm>.OwnedInputStamp InputStamp(LocalWorkspaceViewModel vm)
    {
        Assert.True(vm.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static LocalWorkspaceViewModel.LocalWorkspaceSaveValues ReadRaw(LocalWorkspaceViewModel vm)
    {
        var reader = new object(); var recovery = vm.FormRecovery;
        Assert.True(recovery.TryBorrowCurrentSnapshot(vm, reader, out var borrow));
        LocalWorkspaceViewModel.LocalWorkspaceSaveValues values;
        try
        {
            var input = borrow!.Snapshot.ImmutablePayload.ImmutableRawInput;
            values = new(input.CurrentProjectId, input.EditingProjectId, input.EditingEntryId,
                input.ProjectTitle, input.ProjectDescription, input.EntryTitle, input.EntryBody, input.EntryKind, input.IsCompleted);
        }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, vm, reader)); return values;
    }
    private static Task Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    private sealed class Host
    {
        internal Store Store { get; } = new();
        internal Picker Files { get; } = new();
        internal LocalWorkspaceViewModel Vm { get; }
        internal List<Action> Detach { get; } = [];
        internal List<LocalWorkspaceViewModel.LocalSaveOperation> SaveWorks { get; } = [];
        internal List<LocalWorkspaceViewModel.LocalDeleteOperation> DeleteWorks { get; } = [];
        private readonly List<Task?> _initializers = [];
        private Host() => Vm = new(Store, Files);
        internal static async Task<Host> OpenAsync()
        {
            var h = new Host();
            try
            {
                var refresh = h.Vm.RefreshCommand.ExecuteAsync(null); h._initializers.Add(refresh); await refresh;
                h.Vm.ProjectChoice = h.Store.ProjectA;
                var open = h.Vm.OpenProjectCommand.ExecuteAsync(null); h._initializers.Add(open); await open;
                h.Vm.EntryChoice = h.Store.EntryA;
                var edit = h.Vm.EditEntryCommand.ExecuteAsync(null); h._initializers.Add(edit); await edit;
                h.Vm.AttachmentChoice = h.Store.AttachmentA;
                Assert.False(h.Vm.HasProjectDraft); Assert.False(h.Vm.HasEntryDraft); return h;
            }
            catch (Exception first) { await h.FinishAsync(first); throw; }
        }
        internal string FirstProperty(int kind) => kind == 0 ? nameof(Vm.CurrentProject) : kind == 2 ? nameof(Vm.ProjectTitle) : nameof(Vm.EntryTitle);
        internal void Prepare(int kind)
        { if (kind == 2) { Vm.ProjectTitle = "Draft project"; Vm.ProjectDescription = "Draft details"; }
          else if (kind == 3) { Vm.EntryTitle = "Draft entry"; Vm.EntryBody = "Draft body"; Vm.IsCompleted = false; } }
        internal void Reset(int kind) => Command(kind).Execute(null);
        private ICommand Command(int kind) => kind switch
        { 0 => Vm.NewProjectCommand, 1 => Vm.NewEntryCommand, 2 => Vm.DiscardProjectCommand, 3 => Vm.DiscardEntryCommand, _ => throw new ArgumentOutOfRangeException(nameof(kind)) };
        internal void Watch(string property, bool changing, Action action)
        {
            if (changing)
            {
                PropertyChangingEventHandler listener = (_, args) => { if (args.PropertyName == property) action(); };
                Vm.PropertyChanging += listener; Detach.Add(() => Vm.PropertyChanging -= listener);
            }
            else
            {
                PropertyChangedEventHandler listener = (_, args) => { if (args.PropertyName == property) action(); };
                Vm.PropertyChanged += listener; Detach.Add(() => Vm.PropertyChanged -= listener);
            }
        }
        internal ListBox BoundList(bool attachment)
        {
            var list = new ListBox();
            var items = list.Bind(ItemsControl.ItemsSourceProperty,
                new Binding(attachment ? nameof(Vm.Attachments) : nameof(Vm.Entries)) { Source = Vm });
            var choice = list.Bind(ListBox.SelectedItemProperty,
                new Binding(attachment ? nameof(Vm.AttachmentChoice) : nameof(Vm.EntryChoice)) { Source = Vm, Mode = BindingMode.TwoWay });
            Detach.Add(items.Dispose); Detach.Add(choice.Dispose); Settle(); return list;
        }
        internal TextBox BoundText(string property, bool multiline)
        {
            var text = new TextBox { AcceptsReturn = multiline,
                TextWrapping = multiline ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap };
            var binding = text.Bind(TextBox.TextProperty, new Binding(property) { Source = Vm, Mode = BindingMode.TwoWay });
            Detach.Add(binding.Dispose); Settle(); return text;
        }
        internal void ReleaseAll() { Store.ReleaseAll(); Files.Returned.TrySetResult(null); }
        internal async Task FinishAsync(Exception? original)
        {
            // Capture actual retained work before any release, including starts followed by a harness failure.
            var save = Vm.LastSaveOperation; var delete = Vm.LastDeleteOperation; var selected = Vm.SelectedInputWork;
            if (save is not null && !SaveWorks.Contains(save)) SaveWorks.Add(save);
            if (delete is not null && !DeleteWorks.Contains(delete)) DeleteWorks.Add(delete);
            var tasks = new List<Task?>(_initializers) { save?.ActualFullTask, delete?.ActualFullTask, delete?.AdmissionTask,
                Vm.RefreshCommand.ExecutionTask, Vm.OpenProjectCommand.ExecutionTask, Vm.EditEntryCommand.ExecutionTask,
                Vm.SaveProjectCommand.ExecutionTask, Vm.SaveEntryCommand.ExecutionTask, Vm.ConfirmDeleteEntryCommand.ExecutionTask,
                Vm.AttachCommand.ExecutionTask, selected?.UseTask };
            foreach (var item in SaveWorks) tasks.Add(item.ActualFullTask);
            foreach (var item in DeleteWorks) { tasks.Add(item.ActualFullTask); tasks.Add(item.AdmissionTask); }
            var failures = new PresentationCleanup(original); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            var errors = new HashSet<Exception>(ReferenceEqualityComparer.Instance); if (original is not null) errors.Add(original);
            failures.Attempt(ReleaseAll);
            async Task Join(Task? task)
            {
                if (task is null || !joined.Add(task)) return;
                try { await task; }
                catch (Exception error) { if (errors.Add(error)) failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            foreach (var task in tasks) await Join(task);
            foreach (var item in SaveWorks) { await Join(item.ActualServiceTask); await Join(item.OriginalServiceTask); }
            foreach (var item in DeleteWorks) { await Join(item.WorkerTask); await Join(item.UnderlyingServiceTask); }
            await Join(selected?.PickerTask); await Join(selected?.BodyTask); await Join(selected?.RequestTask);
            foreach (var detach in Detach) failures.Attempt(detach);
            failures.Attempt(Vm.Dispose); failures.ThrowIfFailed();
        }
    }

    private sealed class Store : ILocalWorkspaceService
    {
        internal LocalProjectDto ProjectA { get; private set; } = new(Guid.NewGuid(), "Project A", "Details A", DateTime.UnixEpoch, DateTime.UnixEpoch);
        internal LocalProjectDto ProjectB { get; } = new(Guid.NewGuid(), "Project B", "Details B", DateTime.UnixEpoch, DateTime.UnixEpoch);
        internal WorkspaceEntryDto EntryA { get; }
        internal WorkspaceEntryDto EntryB { get; }
        internal LocalAttachmentDto AttachmentA { get; }
        internal LocalAttachmentDto AttachmentB { get; }
        internal bool HoldSave { get; set; }
        internal bool HoldDelete { get; set; }
        internal int Saves { get; private set; }
        internal int Deletes { get; private set; }
        internal int AttachmentsAdded { get; private set; }
        internal string? SavedTitle { get; private set; }
        internal TaskCompletionSource SaveEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource DeleteEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<LocalProjectDto> _save = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _delete = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? LastSaveTask { get; private set; }
        internal Task? LastDeleteTask { get; private set; }
        private LocalProjectDto? _saved;
        private int _released;
        internal Store()
        {
            EntryA = new(Guid.NewGuid(), ProjectA.Id, WorkspaceEntryKind.Task, "Entry A", "Body A", true, DateTime.UnixEpoch, DateTime.UnixEpoch);
            EntryB = new(Guid.NewGuid(), ProjectA.Id, WorkspaceEntryKind.Note, "Entry B", "Body B", false, DateTime.UnixEpoch, DateTime.UnixEpoch);
            AttachmentA = new(Guid.NewGuid(), EntryA.Id, "A.txt", "text/plain", 4, DateTime.UnixEpoch);
            AttachmentB = new(Guid.NewGuid(), EntryA.Id, "B.txt", "text/plain", 4, DateTime.UnixEpoch);
        }
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([ProjectA, ProjectB]);
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>(projectId == ProjectA.Id ? [EntryA, EntryB] : []);
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LocalAttachmentDto>>(entryId == EntryA.Id ? [AttachmentA, AttachmentB] : []);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
        {
            Saves++; SavedTitle = title; var saved = ProjectA with { Title = title.Trim(), Description = description.Trim() }; _saved = saved;
            var actual = HoldSave && Volatile.Read(ref _released) == 0 ? _save.Task : Task.FromResult(saved);
            LastSaveTask = actual; SaveEntered.TrySetResult(); return actual;
        }
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default)
        { Deletes++; var actual = HoldDelete ? _delete.Task : Task.CompletedTask; LastDeleteTask = actual; DeleteEntered.TrySetResult(); return actual; }
        internal void ReleaseAll() { Volatile.Write(ref _released, 1); if (_saved is { } saved) _save.TrySetResult(saved); _delete.TrySetResult(); }
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool completed, CancellationToken ct = default) =>
            throw new NotSupportedException("Only the original project save is admitted in this reset fixture.");
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException("No project delete in this reset fixture.");
        public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException("No attachment delete in this reset fixture.");
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string name, string type, Stream stream, CancellationToken ct = default)
        { AttachmentsAdded++; throw new NotSupportedException("The synthetic picker returns cancellation, not a file."); }
        public Task CopyAttachmentAsync(Guid id, Stream stream, CancellationToken ct = default) => throw new NotSupportedException("No export in this reset fixture.");
    }
    private sealed class Picker : ILocalAttachmentFiles
    {
        internal bool Hold { get; set; }
        internal int Picks { get; private set; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<ChosenAttachment?> Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
        { Picks++; Entered.TrySetResult(); return Hold ? Returned.Task : Task.FromResult<ChosenAttachment?>(null); }
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string name, Stream stream, CancellationToken ct = default) =>
            throw new NotSupportedException("No export in this reset fixture.");
    }
}
