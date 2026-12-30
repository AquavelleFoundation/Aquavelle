// SPDX-License-Identifier: MPL-2.0
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Localization;

// Managed original read/Dispose suppliers through the existing initialization openRead seam.
// The Tasks gate the actual stream calls; none substitutes for the original whole reader/init Task.
public sealed partial class LanguagePreferenceCommitTests
{
    [AvaloniaTheory]
    [InlineData("read")]
    [InlineData("length")]
    [InlineData("canceled")]
    public async Task PreferenceReadBodyFirstAndCloseFailureKeepExactOriginalsAndFenceNewEntry(string stage)
    {
        var bytes = await PreferenceReadBytesAsync();
        Exception body = stage == "canceled" ? new OperationCanceledException("Original body cancellation") : new IOException("Original read body");
        var close = new IOException("Original once-close");
        var stream = new OwnedPreferenceRead(bytes)
        { ReadFailure = stage == "length" ? null : body, LengthFailure = stage == "length" ? body : null, CloseFailure = close };
        var opens = 0; var service = new AppLocaleService(PreferencePath, _ => { opens++; return stream; });
        var actual = service.InitializeAsync(TestContext.Current.CancellationToken); var original = service.LastInitialization!;
        var observed = await Assert.ThrowsAsync<LocalePreferenceReadFailure>(() => actual);
        var read = Assert.IsType<LocalePreferenceReadOperation>(original.PreferenceRead);
        Assert.Same(read, observed.Read); Assert.Collection(observed.InnerExceptions,
            first => Assert.Same(body, first), second => Assert.Same(close, second));
        Assert.Same(body, read.BodyFailure); Assert.Same(body, read.FirstFailure); Assert.Same(body, original.FirstFailure);
        Assert.Same(close, read.CloseFailure); Assert.Same(observed, read.ReturnedFailure);
        Assert.Same(read.FullTask, original.PreferenceReadTask); Assert.Same(stream.OriginalCloseTask, read.CloseTask);
        Assert.True(read.BodyTask!.IsFaulted || read.BodyTask.IsCanceled); Assert.True(read.CloseTask!.IsFaulted);
        Assert.True(read.CloseAttempted); Assert.False(read.CloseReturned); Assert.Equal(1, stream.CloseCalls);
        Assert.Same(read, service.HeldPreferenceReadClose); Assert.True(service.RetainsPreferenceRead(read));
        Assert.False(original.ApplicationCompleted); Assert.False(original.PreferenceBackingCommitted); Assert.Null(original.ValueRead);
        Assert.Equal("en", service.Preferences.UiLanguage);
        var previousSave = service.LastSave;
        File.Delete(PreferencePath); // A later save must not bypass this held owner through File.Exists(false).
        for (var index = 0; index < 3; index++)
        {
            Assert.Same(observed, await Assert.ThrowsAsync<LocalePreferenceReadFailure>(() => service.InitializeAsync()));
            Assert.Same(observed, await Assert.ThrowsAsync<LocalePreferenceReadFailure>(() => service.SaveAsync(new LocalePreferences(UiLanguage: "de"))));
            Assert.Same(original, service.LastInitialization); Assert.Same(previousSave, service.LastSave);
        }
        Assert.Equal(1, opens); Assert.Equal(1, stream.CloseCalls); Assert.False(File.Exists(PreferencePath));
        Assert.Same(read, service.HeldPreferenceReadClose); Assert.True(service.RetainsPreferenceRead(read));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreferenceReadBothOriginalEightKiBBoundsRetainTheirOwnBodyErrorBeforeClose(bool advertised)
    {
        await PreferenceReadBytesAsync();
        var close = new IOException("Original overlimit close");
        var stream = new OwnedPreferenceRead(new byte[8193]) { ReportedLength = advertised ? 8193 : 0, CloseFailure = close };
        var service = new AppLocaleService(PreferencePath, _ => stream);
        var actual = service.InitializeAsync(TestContext.Current.CancellationToken);
        var observed = await Assert.ThrowsAsync<LocalePreferenceReadFailure>(() => actual);
        var read = service.LastInitialization!.PreferenceRead!;
        var body = Assert.IsType<InvalidDataException>(read.BodyFailure);
        Assert.Collection(observed.InnerExceptions, first => Assert.Same(body, first), second => Assert.Same(close, second));
        Assert.Same(body, service.LastInitialization.FirstFailure); Assert.Null(read.BytesRead);
        Assert.Equal(advertised ? 0 : 9, stream.ReadCalls); Assert.Equal(1, stream.CloseCalls);
        Assert.False(service.LastInitialization.PreferenceBackingCommitted); Assert.False(service.LastInitialization.ApplicationCompleted);
    }

    [AvaloniaFact]
    public async Task PreferenceReadSuccessCannotPublishBytesOrApplyBeforeItsActualOnceCloseReturns()
    {
        var expected = new LocalePreferences(UiLanguage: "fr", ContentLanguage: "ta", FormattingCulture: "en-GB",
            CountryCode: "GB", Currency: "GBP", TimeZone: "UTC", UnitSystem: "imperial");
        var bytes = await PreferenceReadBytesAsync(expected);
        var stream = new OwnedPreferenceRead(bytes) { HoldClose = true };
        var service = new AppLocaleService(PreferencePath, _ => stream);
        var actual = service.InitializeAsync(TestContext.Current.CancellationToken); var original = service.LastInitialization!;
        Exception? first = null;
        try
        {
            await stream.CloseEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var read = original.PreferenceRead!;
            Assert.True(read.BodyTask!.IsCompletedSuccessfully); Assert.Equal(bytes, read.BytesRead);
            Assert.False(actual.IsCompleted); Assert.False(read.FullTask!.IsCompleted); Assert.False(read.CloseTask!.IsCompleted);
            Assert.Same(original.PreferenceReadTask, read.FullTask); Assert.Same(stream.OriginalCloseTask, read.CloseTask);
            Assert.True(service.RetainsPreferenceRead(read)); Assert.Null(original.ValueRead);
            Assert.Equal("en", service.Preferences.UiLanguage); Assert.False(original.PreferenceBackingCommitted);
            stream.ReleaseClose(); await actual;
            Assert.Equal(expected, original.ValueRead); Assert.Equal(expected, service.Preferences);
            Assert.True(original.ApplicationCompleted); Assert.True(read.CloseReturned); Assert.Null(read.FirstFailure);
            Assert.Equal(bytes, read.FullTask.GetAwaiter().GetResult()); Assert.Equal(1, stream.CloseCalls);
            Assert.False(service.RetainsPreferenceRead(read)); Assert.Null(service.HeldPreferenceReadClose);
        }
        catch (Exception error) { first = error; }
        finally
        {
            stream.ReleaseClose(); var failures = new PresentationCleanup(first);
            await JoinInitialTask(actual, failures, first: first); failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task PreferenceReadSuccessfulBodyWithFailedCloseWithholdsItsValueAndKeepsExactCloseError()
    {
        var bytes = await PreferenceReadBytesAsync(); var close = new IOException("Original close only");
        var stream = new OwnedPreferenceRead(bytes) { CloseFailure = close };
        var service = new AppLocaleService(PreferencePath, _ => stream);
        var actual = service.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.Same(close, await Assert.ThrowsAsync<IOException>(() => actual));
        var original = service.LastInitialization!; var read = original.PreferenceRead!;
        Assert.True(read.BodyTask!.IsCompletedSuccessfully); Assert.Equal(bytes, read.BytesRead);
        Assert.Null(read.BodyFailure); Assert.Same(close, read.FirstFailure); Assert.Same(close, original.FirstFailure);
        Assert.Same(close, read.ReturnedFailure); Assert.Same(stream.OriginalCloseTask, read.CloseTask);
        Assert.Null(original.ValueRead); Assert.False(original.PreferenceBackingCommitted); Assert.False(original.ApplicationCompleted);
        Assert.True(service.RetainsPreferenceRead(read)); Assert.Same(read, service.HeldPreferenceReadClose);
        Assert.Equal(1, stream.CloseCalls);
    }

    [AvaloniaFact]
    public async Task PreferenceReadSameFailureObjectAtBothOriginalSitesKeepsBothOrderedOccurrences()
    {
        var bytes = await PreferenceReadBytesAsync(); var same = new IOException("Same actual object at two sites");
        var stream = new OwnedPreferenceRead(bytes) { ReadFailure = same, CloseFailure = same };
        var service = new AppLocaleService(PreferencePath, _ => stream);
        var actual = service.InitializeAsync(TestContext.Current.CancellationToken);
        var observed = await Assert.ThrowsAsync<LocalePreferenceReadFailure>(() => actual);
        Assert.Collection(observed.InnerExceptions, first => Assert.Same(same, first), second => Assert.Same(same, second));
        var read = service.LastInitialization!.PreferenceRead!;
        Assert.Same(same, read.BodyFailure); Assert.Same(same, read.CloseFailure); Assert.Same(same, read.FirstFailure);
        Assert.Equal(1, stream.CloseCalls); Assert.True(service.RetainsPreferenceRead(read));
    }

    [AvaloniaFact]
    public async Task PreferenceReadBodyOnlyFailureDoesNotInventASecondFailureOrCloseAttempt()
    {
        var bytes = await PreferenceReadBytesAsync(); var body = new IOException("Original body only");
        var stream = new OwnedPreferenceRead(bytes) { ReadFailure = body };
        var service = new AppLocaleService(PreferencePath, _ => stream);
        var actual = service.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.Same(body, await Assert.ThrowsAsync<IOException>(() => actual));
        var read = service.LastInitialization!.PreferenceRead!;
        Assert.Same(body, read.FirstFailure); Assert.Same(body, service.LastInitialization.FirstFailure);
        Assert.Null(read.CloseFailure); Assert.True(read.CloseReturned); Assert.True(read.CloseTask!.IsCompletedSuccessfully);
        Assert.Equal(1, stream.CloseCalls); Assert.Null(service.HeldPreferenceReadClose);
        Assert.False(service.RetainsPreferenceRead(read));
        Assert.Same(body, read.BodyFailure); Assert.Same(body, read.ReturnedFailure); // Parent facts survive index removal.
    }

    [AvaloniaFact]
    public async Task PreferenceReadAlreadyEnteredOverlapsKeepTheirOwnLateFailuresButNewRequestsCannotEnter()
    {
        var bytes = await PreferenceReadBytesAsync();
        var a1 = new IOException("Body one"); var b1 = new IOException("Close one");
        var a2 = new IOException("Body two"); var b2 = new IOException("Close two");
        var stream1 = new OwnedPreferenceRead(bytes) { ReadFailure = a1, CloseFailure = b1, HoldClose = true };
        var stream2 = new OwnedPreferenceRead(bytes) { ReadFailure = a2, CloseFailure = b2, HoldClose = true };
        var opens = 0; AppLocaleService? service = null;
        service = new AppLocaleService(PreferencePath, _ =>
        {
            var current = service ?? throw new InvalidOperationException("Original service was not retained before opener");
            var read = current.LastInitialization?.PreferenceRead
                ?? throw new InvalidOperationException("Original read owner was not retained before opener");
            Assert.True(current.RetainsPreferenceRead(read));
            return ++opens == 1 ? stream1 : stream2;
        });
        var first = service.InitializeAsync(TestContext.Current.CancellationToken); var owner1 = service.LastInitialization!;
        Task? second = null; LocaleInitializationOperation? owner2 = null;
        Exception? observed1 = null; Exception? observed2 = null; Exception? failure = null;
        try
        {
            await stream1.CloseEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            second = service.InitializeAsync(TestContext.Current.CancellationToken); owner2 = service.LastInitialization!;
            await stream2.CloseEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.NotSame(owner1, owner2); Assert.Equal(2, opens);
            stream1.ReleaseClose(); observed1 = await Assert.ThrowsAsync<LocalePreferenceReadFailure>(() => first);
            Assert.Same(owner1.PreferenceRead, service.HeldPreferenceReadClose);
            Assert.Same(observed1, await Assert.ThrowsAsync<LocalePreferenceReadFailure>(() => service.InitializeAsync()));
            Assert.Same(observed1, await Assert.ThrowsAsync<LocalePreferenceReadFailure>(() => service.SaveAsync(new LocalePreferences())));
            Assert.Same(owner2, service.LastInitialization); Assert.Equal(2, opens); Assert.False(second.IsCompleted);
            stream2.ReleaseClose(); observed2 = await Assert.ThrowsAsync<LocalePreferenceReadFailure>(() => second!);
            Assert.Same(a1, owner1.FirstFailure); Assert.Same(a2, owner2.FirstFailure);
            Assert.Collection(((LocalePreferenceReadFailure)observed2).InnerExceptions,
                original => Assert.Same(a2, original), close => Assert.Same(b2, close));
            Assert.True(service.RetainsPreferenceRead(owner1.PreferenceRead!)); Assert.True(service.RetainsPreferenceRead(owner2.PreferenceRead!));
            Assert.Same(owner1.PreferenceRead, service.HeldPreferenceReadClose); Assert.Equal(1, stream1.CloseCalls); Assert.Equal(1, stream2.CloseCalls);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            stream1.ReleaseClose(); stream2.ReleaseClose(); var failures = new PresentationCleanup(failure);
            await JoinInitialTask(first, failures, observed1, failure); await JoinInitialTask(second, failures, observed2, failure);
            failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task PreferenceReadExistingFileValidationRetainsActualBodyCloseAndFullTaskBeforeNormalSave()
    {
        var before = await PreferenceReadBytesAsync(); var service = Service();
        var requested = new LocalePreferences(UiLanguage: "de", ContentLanguage: "ar", CountryCode: "DE", Currency: "EUR");
        var actual = service.SaveAsync(requested, TestContext.Current.CancellationToken); await actual;
        var saved = service.LastSave!; var read = Assert.IsType<LocalePreferenceReadOperation>(saved.PreferenceRead);
        Assert.Same(actual, saved.ServiceTask); Assert.Same(read.FullTask, saved.PreferenceReadTask);
        Assert.Equal(before, read.BytesRead); Assert.Equal(before, read.BodyTask!.GetAwaiter().GetResult());
        Assert.True(read.CloseReturned); Assert.True(read.CloseTask!.IsCompletedSuccessfully); Assert.Null(read.FirstFailure);
        Assert.False(service.RetainsPreferenceRead(read)); Assert.Null(service.HeldPreferenceReadClose);
        Assert.True(saved.FileCommitted); Assert.True(saved.ApplicationCompleted); Assert.Equal(requested, await SavedAsync());
    }

    [AvaloniaTheory]
    [InlineData("none")]
    [InlineData("raw")]
    [InlineData("raw-aba")]
    [InlineData("feedback")]
    [InlineData("feedback-aba")]
    [InlineData("discard")]
    public async Task HeldPreferenceReadRefusesTheActualLanguageCommandBeforeCaptureAndPreservesNewerNoticeCallbacks(string callback)
    {
        var bytes = await PreferenceReadBytesAsync(); var close = new IOException("Original held close");
        var stream = new OwnedPreferenceRead(bytes) { CloseFailure = close }; var opens = 0;
        var service = new AppLocaleService(PreferencePath, _ => { opens++; return stream; });
        Assert.Same(close, await Assert.ThrowsAsync<IOException>(() => service.InitializeAsync(TestContext.Current.CancellationToken)));
        var editor = Editor(service);
        editor.UiLanguage = "  தமிழ் raw  "; editor.ContentLanguage = "العربية raw"; editor.FormattingCulture = " raw format ";
        editor.CountryCode = " raw country "; editor.Currency = " raw currency "; editor.TimeZone = " raw zone "; editor.UnitSystem = " raw units ";
        var originalMessage = editor.Message; var fired = false;
        string? newerMessage = null; string? newerLanguage = null;
        System.ComponentModel.PropertyChangingEventHandler notice = (_, change) =>
        {
            if (fired || change.PropertyName != nameof(editor.Message)) return;
            fired = true;
            switch (callback)
            {
                case "raw": editor.UiLanguage = "Newer raw language"; break;
                case "raw-aba": var old = editor.UiLanguage; editor.UiLanguage = "Intermediate language"; editor.UiLanguage = old; break;
                case "feedback": editor.Message = "Newer original feedback"; break;
                case "feedback-aba": editor.Message = "Intermediate feedback"; editor.Message = originalMessage; break;
                case "discard": editor.DiscardCommand.Execute(null); break;
            }
            newerMessage = editor.Message; newerLanguage = editor.UiLanguage;
        };
        editor.PropertyChanging += notice;
        try { await editor.SaveCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= notice; }
        Assert.True(fired); Assert.Equal(newerLanguage, editor.UiLanguage);
        if (callback == "none") Assert.Equal(AppText.Get("ui.language.preference.read.close.pending"), editor.Message);
        else { Assert.Equal(newerMessage, editor.Message); Assert.NotEqual(AppText.Get("ui.language.preference.read.close.pending"), editor.Message); }
        Assert.Null(editor.LastFormSave); Assert.Null(editor.LastPreferenceSave); Assert.Null(service.LastSave);
        AssertLanguageCurrent(editor, snapshot => Assert.Empty(snapshot.ImmutablePayload.Submissions));
        Assert.Equal(callback != "discard", editor.IsDirty); // Original form dirty is separate from the unresolved read-close resource.
        Assert.False(service.HeldPreferenceReadClose!.CloseReturned);
        for (var index = 0; index < 4; index++)
        {
            editor.UiLanguage = "  Later raw தமிழ் " + index + "  "; var raw = LanguageStamp(editor);
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.Same(raw, LanguageStamp(editor));
            AssertLanguageCurrent(editor, snapshot =>
            {
                Assert.Equal(editor.UiLanguage, snapshot.ImmutablePayload.ImmutableRawInput.UiLanguage);
                Assert.Empty(snapshot.ImmutablePayload.Submissions);
            });
            Assert.Null(editor.LastFormSave); Assert.Null(editor.LastPreferenceSave);
        }
        Assert.Equal(1, opens); Assert.Equal(1, stream.CloseCalls); Assert.Same(close, service.HeldPreferenceReadClose!.FirstFailure);
        Assert.Same(stream, service.HeldPreferenceReadClose.Stream); Assert.Null(service.LastSave);
    }

    [AvaloniaTheory]
    [InlineData("body")]
    [InlineData("open")]
    public async Task PreferenceReadRepeatedObservedBodyOrOpenerFaultsRemoveOnlyRedundantServiceIndex(string stage)
    {
        var originalBytes = await PreferenceReadBytesAsync(); var opens = 0;
        Exception? supplied = null; OwnedPreferenceRead? suppliedStream = null;
        var service = new AppLocaleService(PreferencePath, _ =>
        {
            opens++;
            if (stage == "open") ExceptionDispatchInfo.Capture(supplied!).Throw();
            suppliedStream = new OwnedPreferenceRead(originalBytes) { ReadFailure = supplied };
            return suppliedStream;
        });
        var retainedParents = new List<LocaleInitializationOperation>();
        for (var index = 0; index < 24; index++)
        {
            supplied = new IOException("Original " + stage + " failure " + index); suppliedStream = null;
            var actual = service.InitializeAsync(TestContext.Current.CancellationToken); var parent = service.LastInitialization!;
            Assert.Same(supplied, await Assert.ThrowsAsync<IOException>(() => actual));
            var read = Assert.IsType<LocalePreferenceReadOperation>(parent.PreferenceRead);
            Assert.Same(actual, parent.ServiceTask); Assert.Same(read.FullTask, parent.PreferenceReadTask);
            Assert.Same(supplied, parent.FirstFailure); Assert.Same(supplied, read.BodyFailure); Assert.Same(supplied, read.ReturnedFailure);
            Assert.True(read.OpenEntered); Assert.Equal(stage != "open", read.OpenReturned);
            Assert.False(service.RetainsPreferenceRead(read)); Assert.Null(service.HeldPreferenceReadClose);
            if (stage == "body")
            {
                Assert.Same(suppliedStream, read.Stream); Assert.Equal(1, suppliedStream!.CloseCalls);
                Assert.True(read.CloseReturned); Assert.True(read.CloseTask!.IsCompletedSuccessfully);
            }
            else
            {
                Assert.Null(read.Stream); Assert.False(read.CloseAttempted); Assert.Null(read.CloseReturn); Assert.Null(read.CloseTask);
                // The opener threw before returning a stream. This is no physical no-open assertion.
            }
            Assert.NotNull(read.BodyTask); Assert.True(read.BodyTask!.IsCompleted); Assert.True(read.FullTask!.IsCompleted);
            retainedParents.Add(parent); // Original parent facts remain inspectable across later actual requests.
        }
        Assert.Equal(24, opens);
        foreach (var parent in retainedParents)
        {
            Assert.NotNull(parent.PreferenceRead); Assert.Same(parent.FirstFailure, parent.PreferenceRead!.FirstFailure);
            Assert.Same(parent.PreferenceRead!.FullTask, parent.PreferenceReadTask); Assert.False(service.RetainsPreferenceRead(parent.PreferenceRead));
        }
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(PreferencePath, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task PreferenceSaveRepeatedExistingFileBodyRefusalsKeepOriginalReceiptErrorsWithoutServiceIndexHistory()
    {
        Directory.CreateDirectory(_directory); var bytes = new byte[8193];
        await File.WriteAllBytesAsync(PreferencePath, bytes, TestContext.Current.CancellationToken);
        var service = Service(); var parents = new List<LocalePreferenceSaveReceipt>();
        for (var index = 0; index < 24; index++)
        {
            var actual = service.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
            var observed = await Assert.ThrowsAsync<InvalidDataException>(() => actual);
            var parent = service.LastSave!; var read = Assert.IsType<LocalePreferenceReadOperation>(parent.PreferenceRead);
            Assert.Same(actual, parent.ServiceTask); Assert.Same(read.FullTask, parent.PreferenceReadTask);
            Assert.Same(observed, parent.FirstFailure); Assert.Same(observed, parent.BodyFailure);
            Assert.Same(observed, read.BodyFailure); Assert.Same(observed, read.ReturnedFailure);
            Assert.True(read.OpenEntered); Assert.True(read.OpenReturned); Assert.NotNull(read.Stream);
            Assert.True(read.CloseReturned); Assert.True(read.CloseTask!.IsCompletedSuccessfully);
            Assert.False(service.RetainsPreferenceRead(read)); Assert.Null(service.HeldPreferenceReadClose);
            Assert.False(parent.FileCommitted); Assert.False(parent.ApplicationCompleted); Assert.Null(parent.WriteTask); Assert.Null(parent.TemporaryPath);
            parents.Add(parent);
        }
        Assert.All(parents, parent =>
        {
            Assert.Same(parent.FirstFailure, parent.PreferenceRead!.FirstFailure);
            Assert.Same(parent.PreferenceRead!.FullTask, parent.PreferenceReadTask);
            Assert.False(service.RetainsPreferenceRead(parent.PreferenceRead));
        });
        Assert.Equal(bytes, await File.ReadAllBytesAsync(PreferencePath, TestContext.Current.CancellationToken));
        // Existing receipt.Previous retention is a separate R1074 duty, not pruned by this reader-index correction.
    }

    private async Task<byte[]> PreferenceReadBytesAsync(LocalePreferences? value = null)
    {
        Directory.CreateDirectory(_directory);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value ?? new LocalePreferences(UiLanguage: "fr", ContentLanguage: "ta"),
            LocaleJsonContext.Default.LocalePreferences);
        await File.WriteAllBytesAsync(PreferencePath, bytes, TestContext.Current.CancellationToken); return bytes;
    }
    private sealed class OwnedPreferenceRead(byte[] bytes) : MemoryStream(bytes)
    {
        private readonly TaskCompletionSource _releaseClose = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource CloseEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool HoldClose { get; init; }
        internal Exception? ReadFailure { get; init; }
        internal Exception? LengthFailure { get; init; }
        internal Exception? CloseFailure { get; init; }
        internal long? ReportedLength { get; init; }
        internal int ReadCalls { get; private set; }
        internal int CloseCalls { get; private set; }
        internal Task? OriginalCloseTask { get; private set; }
        public override long Length
        { get { if (LengthFailure is { } error) ExceptionDispatchInfo.Capture(error).Throw(); return ReportedLength ?? base.Length; } }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            ReadCalls++;
            return ReadFailure is { } error ? ValueTask.FromException<int>(error) : base.ReadAsync(buffer, ct);
        }
        internal void ReleaseClose() => _releaseClose.TrySetResult();
        public override ValueTask DisposeAsync()
        {
            CloseCalls++; if (!HoldClose) ReleaseClose();
            var actual = CloseAsync(); OriginalCloseTask = actual; CloseEntered.TrySetResult(); return new(actual);
        }
        private async Task CloseAsync()
        {
            await _releaseClose.Task;
            if (CloseFailure is { } error) ExceptionDispatchInfo.Capture(error).Throw();
            await base.DisposeAsync();
        }
    }
}
