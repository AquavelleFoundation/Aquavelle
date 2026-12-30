// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Localization;
using LocalePreferences = Aquavelle.UI.Localization.LocalePreferences;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaTheory] [InlineData("language")] [InlineData("community")]
    public async Task ActualLocaleApplyClosesTheOldMainRootBeforeItsOriginalPreferenceNotice(string route)
    {
        using var resources = new LocaleBeforeResourceScope();
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            Assert.True(host.Main.Navigate(route)); host.Open();
            var locale = host.Workspace.Locale; Assert.NotNull(locale.OriginalPresentationPublisher);
            var view = route == "language"
                ? (Control)Assert.Single(host.Window.GetVisualDescendants().OfType<LanguageView>())
                : Assert.Single(host.Window.GetVisualDescendants().OfType<CommunityView>());
            var action = route == "language" ? "SaveAction" : "RefreshAction";
            var old = Assert.IsType<PresentationCommandSlot>(view.FindControl<Button>(action)!.Command);
            Assert.True(old.CanExecute(null)); var noticed = 0;
            locale.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(locale.Preferences)) return;
                noticed++; Assert.False(old.CanExecute(null)); old.Execute(null);
            };
            var actual = locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken); await actual;
            Assert.Equal(1, noticed); Assert.True(locale.LastSave!.ApplicationCompleted); Assert.False(old.CanExecute(null));
            ProjectOwnedSettle(host.Window);
            var current = route == "language"
                ? (Control)Assert.Single(host.Window.GetVisualDescendants().OfType<LanguageView>())
                : Assert.Single(host.Window.GetVisualDescendants().OfType<CommunityView>());
            Assert.NotSame(view, current);
            Assert.True(Assert.IsType<PresentationCommandSlot>(current.FindControl<Button>(action)!.Command).CanExecute(null));
        }
        catch (Exception error) { first = error; }
        finally { var failures = new PresentationCleanup(first); await host.Finish(failures); failures.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task OriginalBeforeEntryRetainsTheCommittedReceiptAndEntersBackingAndCallbacksOnlyOnce()
    {
        using var resources = new LocaleBeforeResourceScope();
        var locale = BeforeLocale("once"); var original = locale.Preferences; var entries = 0; var changed = 0;
        locale.OriginalPresentationPublisher = input =>
        {
            entries++; Assert.Same(original, locale.Preferences);
            var receipt = locale.LastSave!; Assert.True(receipt.FileCommitted); Assert.NotNull(receipt.ServiceTask);
            Assert.True(receipt.WriteTask!.IsCompletedSuccessfully); Assert.Same(receipt, locale.PendingApplication);
            input(); input();
        };
        locale.Changed += (_, _) => changed++;
        var actual = locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken); await actual;
        Assert.Equal(1, entries); Assert.Equal(1, changed); Assert.Equal("fr", locale.Preferences.UiLanguage);
        Assert.Same(actual, locale.LastSave!.ServiceTask); Assert.True(locale.LastSave.ApplicationCompleted);
    }

    [AvaloniaFact]
    public async Task RefusedOriginalApplyKeepsTheActualSavedTuplePendingAndExplicitReconciliationDoesNotWriteAgain()
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("refusal");
        locale.OriginalPresentationPublisher = _ => { };
        var actual = locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => actual); var receipt = locale.LastSave!;
        Assert.True(receipt.FileCommitted); Assert.False(receipt.ApplicationCompleted); Assert.Same(first, receipt.FirstFailure);
        Assert.Same(receipt, locale.PendingApplication); Assert.Equal("en", locale.Preferences.UiLanguage);
        var bytes = await File.ReadAllBytesAsync(BeforeLocalePath("refusal"), TestContext.Current.CancellationToken);
        var write = receipt.WriteTask; locale.OriginalPresentationPublisher = null; locale.ReconcileSavedPreferences();
        Assert.True(receipt.ApplicationReconciled); Assert.False(receipt.ApplicationCompleted); Assert.Null(locale.PendingApplication);
        Assert.Same(write, receipt.WriteTask); Assert.Same(actual, receipt.ServiceTask); Assert.Same(first, receipt.FirstFailure);
        Assert.Equal("fr", locale.Preferences.UiLanguage);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(BeforeLocalePath("refusal"), TestContext.Current.CancellationToken));
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task PublisherFailureKeepsTheRawFirstAndTheKnownCommitWithoutApplicationSuccess(bool afterOriginal)
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("failure");
        var first = new IOException("original locale publisher failure"); var entered = 0;
        locale.OriginalPresentationPublisher = input => { entered++; if (afterOriginal) input(); throw first; };
        var actual = locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual)); var receipt = locale.LastSave!;
        Assert.Equal(1, entered); Assert.True(receipt.FileCommitted); Assert.False(receipt.ApplicationCompleted);
        Assert.Same(first, receipt.FirstFailure); Assert.Same(first, receipt.ApplyFailure); Assert.Same(receipt, locale.PendingApplication);
        Assert.Equal(afterOriginal ? "fr" : "en", locale.Preferences.UiLanguage);
    }

    [AvaloniaFact]
    public async Task SwallowedOriginalCallbackFailureCannotBecomeSuccessfulApplication()
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("swallowed");
        var first = new IOException("original locale Changed failure"); var callbacks = 0;
        locale.Changed += (_, _) => { callbacks++; throw first; };
        locale.OriginalPresentationPublisher = input => { try { input(); } catch (IOException) { } input(); };
        var actual = locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual));
        Assert.Equal(1, callbacks); Assert.Same(first, locale.LastSave!.FirstFailure);
        Assert.False(locale.LastSave.ApplicationCompleted); Assert.NotNull(locale.PendingApplication);
    }

    [AvaloniaTheory] [InlineData("preference")] [InlineData("pack")] [InlineData("initialization")]
    public async Task SwallowedOriginalThenDistinctPublisherFailureRetainsBothExactObjectsInOrder(string path)
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("ordered-" + path);
        if (path == "pack") await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        var first = new IOException("original locale callback A"); var later = new InvalidOperationException("later publisher B");
        var entries = 0; locale.Changed += (_, _) => throw first;
        locale.OriginalPresentationPublisher = input =>
        {
            entries++;
            try { input(); } catch (IOException error) { Assert.Same(first, error); }
            throw later;
        };
        using var source = new MemoryStream(BeforeLocalePackBytes(locale));
        var actual = path == "initialization" ? locale.InitializeAsync(TestContext.Current.CancellationToken)
            : path == "pack" ? locale.ImportPackAsync(source, TestContext.Current.CancellationToken)
            : locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        var failure = await Assert.ThrowsAsync<LocalePresentationFailure>(() => actual);
        Assert.Equal(1, entries); Assert.Same(first, failure.OriginalFailure); Assert.Same(later, failure.PublisherFailure);
        Assert.Collection(failure.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(later, error));
        if (path == "initialization")
        {
            var operation = locale.LastInitialization!; Assert.Same(actual, operation.ServiceTask);
            Assert.Same(first, operation.FirstFailure); Assert.True(operation.PreferenceBackingCommitted);
            Assert.False(operation.ApplicationCompleted);
        }
        else if (path == "pack")
        {
            var receipt = locale.LastPackImport!; Assert.Same(actual, receipt.ServiceTask); Assert.Same(first, receipt.FirstFailure);
            Assert.Same(failure, receipt.ApplyFailure); Assert.True(receipt.FileCommitted); Assert.False(receipt.ApplicationCompleted);
            Assert.Same(receipt, locale.PendingPackApplication);
        }
        else
        {
            var receipt = locale.LastSave!; Assert.Same(actual, receipt.ServiceTask); Assert.Same(first, receipt.FirstFailure);
            Assert.Same(failure, receipt.ApplyFailure); Assert.True(receipt.FileCommitted); Assert.False(receipt.ApplicationCompleted);
            Assert.Same(receipt, locale.PendingApplication);
        }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task OriginalMainStyleAggregateIsNotDuplicatedReorderedOrReplaced(bool aggregateOriginal)
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("aggregate");
        Exception first = aggregateOriginal ? new AggregateException("original aggregate A", new IOException("original leaf"))
            : new IOException("original A");
        var later = new InvalidOperationException("later B"); AggregateException? returned = null;
        locale.Changed += (_, _) => throw first;
        locale.OriginalPresentationPublisher = input =>
        {
            var cleanup = new PresentationCleanup(); cleanup.Attempt(input); cleanup.Attempt(() => throw later);
            try { cleanup.ThrowIfFailed(); } catch (AggregateException error) { returned = error; throw; }
        };
        var actual = locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        var failure = await Assert.ThrowsAsync<AggregateException>(() => actual); Assert.Same(returned, failure);
        Assert.Collection(failure.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(later, error));
        Assert.Same(failure, locale.LastSave!.ApplyFailure); Assert.False(locale.LastSave.ApplicationCompleted);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task StartupApplicationCompletionWaitsForPublisherReturnAndPermanentCurrentness(bool throws)
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("startup-return");
        var first = new IOException("publisher after original"); Action<Action>? publisher = null;
        publisher = input =>
        {
            input(); Assert.True(locale.LastInitialization!.PreferenceBackingCommitted);
            Assert.False(locale.LastInitialization.ApplicationCompleted);
            if (throws) throw first;
            locale.OriginalPresentationPublisher = action => action(); locale.OriginalPresentationPublisher = publisher;
        };
        locale.OriginalPresentationPublisher = publisher;
        var editor = new LanguageViewModel(locale, new NoFiles()); using var initial = editor.CaptureInitialLocaleEditor();
        var actual = locale.InitializeAsync(TestContext.Current.CancellationToken); var operation = locale.LastInitialization!;
        if (throws) Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual)); else await actual;
        Assert.Same(actual, operation.ServiceTask); Assert.True(operation.PreferenceBackingCommitted);
        Assert.False(operation.ApplicationCompleted); Assert.True(locale.OwnsInitialization(operation));
        if (throws) Assert.Same(first, operation.FirstFailure); else Assert.Null(operation.FirstFailure);
        Assert.False(editor.CanCompleteInitialLocale(initial, operation));
    }

    [AvaloniaFact]
    public async Task ExplicitKnownSaveDoesNotCompleteWhenPublisherInvalidatesAfterOriginalReturn()
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("save-return"); Action<Action>? publisher = null;
        publisher = input =>
        {
            input(); locale.OriginalPresentationPublisher = action => action(); locale.OriginalPresentationPublisher = publisher;
        };
        locale.OriginalPresentationPublisher = publisher;
        var actual = locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => actual); var receipt = locale.LastSave!;
        Assert.Equal("fr", locale.Preferences.UiLanguage); Assert.True(receipt.FileCommitted);
        Assert.False(receipt.ApplicationCompleted); Assert.Same(receipt, locale.PendingApplication); Assert.Same(actual, receipt.ServiceTask);
    }

    [AvaloniaTheory] [InlineData("new-input")] [InlineData("publisher-aba")]
    public async Task OlderApplyCannotAdoptNewerRetirementInputOrPublisherAba(string change)
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("retired"); var armed = true;
        Action<Action>? publisher = null;
        publisher = input =>
        {
            if (armed)
            {
                armed = false;
                if (change == "new-input") locale.RemovePack();
                else { locale.OriginalPresentationPublisher = action => action(); locale.OriginalPresentationPublisher = publisher; }
            }
            input();
        };
        locale.OriginalPresentationPublisher = publisher;
        var actual = locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => actual);
        Assert.Equal("en", locale.Preferences.UiLanguage); Assert.True(locale.LastSave!.FileCommitted);
        Assert.False(locale.LastSave.ApplicationCompleted); Assert.Same(locale.LastSave, locale.PendingApplication);
    }

    [AvaloniaTheory] [InlineData("property")] [InlineData("changed")]
    public async Task NewerApplyFromAPropertyOrChangedObserverStopsTheOlderRemainingNotices(string phase)
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("notices"); var armed = true; var later = 0;
        void Newer()
        {
            if (!armed) return; armed = false; locale.RemovePack();
        }
        if (phase == "property") locale.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(locale.Preferences)) Newer(); };
        else locale.Changed += (_, _) => Newer();
        locale.Changed += (_, _) => later++;
        var actual = locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => actual);
        Assert.Equal(1, later); // The new Apply only; the older multicast tail is retired.
        Assert.False(locale.LastSave!.ApplicationCompleted); Assert.NotNull(locale.PendingApplication);
    }

    [AvaloniaFact]
    public async Task RefusedPackApplyKeepsTheExactCommittedBytesAndReconcilesWithoutImportReplay()
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("pack-refusal");
        await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        var bytes = BeforeLocalePackBytes(locale); locale.OriginalPresentationPublisher = _ => { };
        using var source = new MemoryStream(bytes); var actual = locale.ImportPackAsync(source, TestContext.Current.CancellationToken);
        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => actual); var receipt = locale.LastPackImport!;
        Assert.True(receipt.FileCommitted); Assert.False(receipt.ApplicationCompleted); Assert.Same(first, receipt.FirstFailure);
        Assert.Same(receipt, locale.PendingPackApplication); Assert.Equal("Home", locale["home"]);
        var write = receipt.WriteTask; var path = BeforeLocalePath("pack-refusal") + ".aqpack.json";
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        locale.OriginalPresentationPublisher = null; locale.ReconcileSavedPack();
        Assert.True(receipt.ApplicationReconciled); Assert.False(receipt.ApplicationCompleted); Assert.Null(locale.PendingPackApplication);
        Assert.Equal("Accueil", locale["home"]); Assert.Same(write, receipt.WriteTask); Assert.Same(actual, receipt.ServiceTask);
        Assert.Same(first, receipt.FirstFailure); Assert.Equal(bytes, receipt.RawBytes);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task PackImportAndRemovalPublishBeforeOriginalCatalogueAndFileRemovalWithoutChangingRawPackBytes()
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("pack");
        await locale.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        var bytes = BeforeLocalePackBytes(locale); var calls = 0; var path = BeforeLocalePath("pack") + ".aqpack.json";
        locale.OriginalPresentationPublisher = input =>
        {
            calls++;
            if (calls == 1)
            {
                Assert.True(locale.LastPackImport!.FileCommitted); Assert.Equal("Home", locale["home"]);
                Assert.Equal(bytes, File.ReadAllBytes(path));
            }
            else { Assert.True(File.Exists(path)); Assert.Equal("Accueil", locale["home"]); }
            input();
        };
        using var source = new MemoryStream(bytes); var actual = locale.ImportPackAsync(source, TestContext.Current.CancellationToken); await actual;
        var receipt = locale.LastPackImport!; Assert.Same(actual, receipt.ServiceTask); Assert.Equal(bytes, receipt.RawBytes);
        Assert.True(receipt.ApplicationCompleted); Assert.Equal("Accueil", locale["home"]);
        locale.RemovePack(); Assert.Equal(2, calls); Assert.False(File.Exists(path)); Assert.Equal("Home", locale["home"]);
        Assert.Equal("fr", locale.Preferences.UiLanguage); Assert.Equal(bytes, receipt.RawBytes);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task StartupPublishesCachedCatalogueOrProblemBeforeBackingAndRetainsOriginalReadTasks(bool invalidPack)
    {
        using var resources = new LocaleBeforeResourceScope(); var locale = BeforeLocale("startup"); var path = BeforeLocalePath("startup");
        Directory.CreateDirectory(_directory);
        var preferences = JsonSerializer.SerializeToUtf8Bytes(new LocalePreferences(UiLanguage: "fr"), LocaleJsonContext.Default.LocalePreferences);
        var pack = invalidPack ? "{}"u8.ToArray() : BeforeLocalePackBytes(locale);
        await File.WriteAllBytesAsync(path, preferences, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(path + ".aqpack.json", pack, TestContext.Current.CancellationToken);
        var originalDisclosure = locale.PackDisclosure; var publications = 0;
        locale.OriginalPresentationPublisher = input =>
        {
            publications++;
            if (publications == 1) Assert.Equal(originalDisclosure, locale.PackDisclosure);
            Assert.Equal("en", locale.Preferences.UiLanguage); input();
        };
        var actual = locale.InitializeAsync(TestContext.Current.CancellationToken); var operation = locale.LastInitialization!; await actual;
        Assert.Equal(2, publications); Assert.Same(actual, operation.ServiceTask); Assert.NotNull(operation.PackTask);
        Assert.NotNull(operation.PackReadTask); Assert.NotNull(operation.PreferenceReadTask); Assert.True(operation.ApplicationCompleted);
        Assert.Equal(invalidPack, operation.PackFailure is not null); Assert.Null(operation.FirstFailure);
        Assert.Equal("fr", locale.Preferences.UiLanguage); Assert.Null(locale.LastSave); Assert.Null(locale.LastPackImport);
        Assert.Equal(pack, await File.ReadAllBytesAsync(path + ".aqpack.json", TestContext.Current.CancellationToken));
        Assert.Equal(preferences, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task MainReleasesOnlyItsOwnLocaleCallbackAndStandaloneStartupStillUsesTheOriginalPath(bool replacement)
    {
        using var resources = new LocaleBeforeResourceScope();
        var standalone = BeforeLocale("standalone"); Assert.Null(standalone.OriginalPresentationPublisher);
        var initial = standalone.InitializeAsync(TestContext.Current.CancellationToken); await initial;
        Assert.Same(initial, standalone.LastInitialization!.ServiceTask); Assert.True(standalone.LastInitialization.ApplicationCompleted);
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); var locale = host.Workspace.Locale;
        Action<Action> newer = input => input(); if (replacement) locale.OriginalPresentationPublisher = newer;
        var failures = new PresentationCleanup(); await host.Finish(failures); failures.ThrowIfFailed();
        if (replacement) Assert.Same(newer, locale.OriginalPresentationPublisher); else Assert.Null(locale.OriginalPresentationPublisher);
    }

    private string BeforeLocalePath(string name) => Path.Combine(_directory, "locale-before-" + name + ".json");
    private AppLocaleService BeforeLocale(string name) => new(BeforeLocalePath(name));
    private static byte[] BeforeLocalePackBytes(AppLocaleService locale) => JsonSerializer.SerializeToUtf8Bytes(new LocalePack
    {
        Manifest = new() { PackId = "before-fr", Target = "app", LanguageTag = "fr", ReferenceCatalogSha256 = locale.OriginalCatalogSha256,
            Publisher = "Source fixture", Quality = "machine-preview", LicenseSpdx = "MPL-2.0", LicenseText = "Source fixture licence", PluralRules = [] },
        Messages = new() { ["home"] = "Accueil" }
    }, PlatformJsonContext.Default.LocalePack);
    private sealed class LocaleBeforeResourceScope : IDisposable
    {
        private readonly Action _restore;
        internal LocaleBeforeResourceScope()
        {
            var resources = Avalonia.Application.Current!.Resources; var original = resources.ToArray();
            _restore = () => { resources.Clear(); foreach (var pair in original) resources[pair.Key] = pair.Value; };
        }
        public void Dispose() => _restore();
    }
}
