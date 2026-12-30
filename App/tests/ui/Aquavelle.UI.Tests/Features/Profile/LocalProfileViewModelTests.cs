// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Recovery;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Profile;
using Microsoft.Extensions.Logging.Abstractions;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Features.Home;

namespace Aquavelle.UI.Tests.Features.Profile;

public sealed class LocalProfileViewModelTests
{
    [Fact]
    public async Task InitializationFailureIsVisibleAndRetryRestoresReadiness()
    {
        var database = new Initialization { Fail = true };
        var profiles = new Profiles();
        using var viewModel = new LocalProfileViewModel(new AppInfo(), database, profiles, new Accessibility(), NullLogger<LocalProfileViewModel>.Instance);
        await viewModel.InitializeCommand.ExecuteAsync(null);
        Assert.True(viewModel.HasError);
        Assert.False(viewModel.IsReady);
        Assert.False(viewModel.SaveCommand.CanExecute(null));
        Assert.Equal(0, profiles.Reads);
        Assert.Equal(Aquavelle.UI.Localization.AppText.Get("ui.could.not.open.your.local.workspace"), viewModel.StatusMessage);
        Assert.Equal("The key is unavailable. Your data has been kept.", viewModel.StartupRecoveryDetails);

        database.Fail = false;
        await viewModel.InitializeCommand.ExecuteAsync(null);
        Assert.False(viewModel.HasError);
        Assert.True(viewModel.IsReady);
        Assert.False(viewModel.IsInitializing);
        Assert.Empty(viewModel.StartupRecoveryDetails);
        Assert.True(viewModel.SaveCommand.CanExecute(null));
        Assert.Equal("Local user", viewModel.DisplayName);
        Assert.Equal(Currency.USD, viewModel.PreferredCurrency);
    }

    [Fact]
    public async Task NameValidationShowsGuidanceWithoutExceptionDiagnosticDetails()
    {
        var profiles = new Profiles { SaveError = new ArgumentException("Internal validation detail.", "displayName") };
        using var viewModel = new LocalProfileViewModel(new AppInfo(), new Initialization(), profiles, new Accessibility(), NullLogger<LocalProfileViewModel>.Instance);
        await viewModel.InitializeCommand.ExecuteAsync(null);
        viewModel.DisplayName = string.Empty;

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Contains("name", viewModel.SaveMessage);
        Assert.Contains("100", viewModel.SaveMessage);
        Assert.DoesNotContain("Internal validation", viewModel.SaveMessage);
        Assert.DoesNotContain("Parameter", viewModel.SaveMessage);
        Assert.False(viewModel.IsSaving);
        Assert.True(viewModel.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task NavigationKeepsDraftAndSavedGreetingUntilExplicitSave()
    {
        var profile = new LocalProfileViewModel(new AppInfo(), new Initialization(), new Profiles(), new Accessibility(), NullLogger<LocalProfileViewModel>.Instance);
        using var shell = new MainViewModel(profile, new AppearanceViewModel(new Preferences(), new ManualVisualEnvironment()));
        await shell.InitializeAsync();
        var home = Assert.IsType<HomeViewModel>(shell.Modules[0].ViewModel);
        shell.Navigate("profile");
        profile.DisplayName = "Unsaved draft";
        shell.Navigate("appearance");
        shell.Navigate("home");
        Assert.Equal("Unsaved draft", profile.DisplayName);
        Assert.Equal("Hello, Local user", home.Greeting);
        Assert.True(profile.IsDirty);
        shell.Navigate("profile");
        await profile.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Hello, Unsaved draft", home.Greeting);
        Assert.False(profile.IsDirty);
    }

    [Fact]
    public async Task DiscardRestoresSavedNameAndCurrencyWithoutSaving()
    {
        using var profile = new LocalProfileViewModel(new AppInfo(), new Initialization(), new Profiles(), new Accessibility(), NullLogger<LocalProfileViewModel>.Instance);
        await profile.InitializeCommand.ExecuteAsync(null);
        profile.DisplayName = "Draft";
        profile.PreferredCurrency = Currency.EUR;
        profile.DiscardCommand.Execute(null);
        Assert.Equal("Local user", profile.DisplayName);
        Assert.Equal(Currency.USD, profile.PreferredCurrency);
        Assert.False(profile.IsDirty);
    }

    [AvaloniaTheory]
    [InlineData("Changing")]
    [InlineData("Changed")]
    [InlineData("SaveAvailability")]
    [InlineData("DiscardAvailability")]
    public async Task InitializationOpeningFailureReleasesTheExactOwnerBeforeAnyDatabaseWork(string boundary)
    {
        var runs = new InitializationRuns(); var profile = NewInitializingProfile(runs);
        var original = new IOException("Initialization opening observer failed");
        Task? full = null; Exception? first = null; var observed = false; var fired = false;
        Action fail = () => { if (!fired) { fired = true; throw original; } };
        PropertyChangingEventHandler changing = (_, args) =>
        { if (boundary == "Changing" && args.PropertyName == nameof(profile.IsInitializing) && !profile.IsInitializing) fail(); };
        PropertyChangedEventHandler changed = (_, args) =>
        { if (boundary == "Changed" && args.PropertyName == nameof(profile.IsInitializing) && profile.IsInitializing) fail(); };
        EventHandler save = (_, _) => { if (boundary == "SaveAvailability" && profile.IsInitializing) fail(); };
        EventHandler discard = (_, _) => { if (boundary == "DiscardAvailability" && profile.IsInitializing) fail(); };
        profile.PropertyChanging += changing; profile.PropertyChanged += changed;
        profile.SaveCommand.CanExecuteChanged += save; profile.DiscardCommand.CanExecuteChanged += discard;
        try
        {
            full = profile.InitializeCommand.ExecuteAsync(null);
            Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => full!)); observed = true;
            Assert.True(fired); Assert.False(profile.IsInitializing); Assert.False(profile.IsReady);
            Assert.Equal(0, runs.Initializations); Assert.Equal(0, runs.Reads); Assert.Equal(0, runs.Saves);
            profile.PropertyChanging -= changing; profile.PropertyChanged -= changed;
            profile.SaveCommand.CanExecuteChanged -= save; profile.DiscardCommand.CanExecuteChanged -= discard;
            await profile.InitializeCommand.ExecuteAsync(null);
            Assert.True(profile.IsReady); Assert.False(profile.IsInitializing); Assert.False(profile.HasError);
            Assert.Equal(runs.Values[0].DisplayName, profile.DisplayName); Assert.Equal(1, runs.Reads);
        }
        catch (Exception error) { first = error; }
        finally
        {
            profile.PropertyChanging -= changing; profile.PropertyChanged -= changed;
            profile.SaveCommand.CanExecuteChanged -= save; profile.DiscardCommand.CanExecuteChanged -= discard;
            await FinishInitializationCaseAsync(profile, runs, first, observed ? null : full);
        }
    }

    [AvaloniaTheory]
    [InlineData(nameof(LocalProfileViewModel.HasError))]
    [InlineData(nameof(LocalProfileViewModel.StatusMessage))]
    [InlineData(nameof(LocalProfileViewModel.SaveMessage))]
    [InlineData(nameof(LocalProfileViewModel.ValidationTarget))]
    public async Task InitializationOpeningFeedbackFailureAlsoReleasesItsLoadingOwner(string property)
    {
        var runs = new InitializationRuns(); var profile = NewInitializingProfile(runs);
        profile.HasError = true; profile.StatusMessage = "Earlier opening status";
        profile.SaveMessage = "Earlier feedback"; profile.ValidationTarget = "Earlier target";
        var original = new IOException("Opening feedback failed");
        Task? full = null; Exception? first = null; var observed = false; var fired = false;
        PropertyChangedEventHandler changed = (_, args) =>
        { if (!fired && args.PropertyName == property) { fired = true; throw original; } };
        profile.PropertyChanged += changed;
        try
        {
            full = profile.InitializeCommand.ExecuteAsync(null);
            Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => full!)); observed = true;
            Assert.True(fired); Assert.False(profile.IsInitializing); Assert.False(profile.IsReady);
            Assert.Equal(0, runs.Initializations); Assert.Equal(0, runs.Reads); Assert.Equal(0, runs.Saves);
            profile.PropertyChanged -= changed;
            await profile.InitializeCommand.ExecuteAsync(null);
            Assert.True(profile.IsReady); Assert.False(profile.IsInitializing); Assert.False(profile.HasError);
        }
        catch (Exception error) { first = error; }
        finally
        {
            profile.PropertyChanged -= changed;
            await FinishInitializationCaseAsync(profile, runs, first, observed ? null : full);
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InitializationOpeningStopOrDisposeRefusesWorkAndHasNoLateLoadingNotice(bool dispose, bool afterChanging)
    {
        var runs = new InitializationRuns(); var profile = NewInitializingProfile(runs);
        var cleanup = new PresentationCleanup(); Task? full = null; Task? stopping = null;
        Exception? first = null; var fired = false; var notifications = 0; var afterStop = -1;
        void Stop()
        {
            if (fired) return; fired = true;
            if (dispose) profile.Dispose(); else stopping = profile.BeginStop(cleanup);
            afterStop = notifications;
        }
        PropertyChangingEventHandler changing = (_, args) =>
        { if (!afterChanging && args.PropertyName == nameof(profile.IsInitializing)) Stop(); };
        PropertyChangedEventHandler changed = (_, args) =>
        {
            notifications++;
            if (afterChanging && args.PropertyName == nameof(profile.IsInitializing) && profile.IsInitializing) Stop();
        };
        profile.PropertyChanging += changing; profile.PropertyChanged += changed;
        try
        {
            full = profile.InitializeCommand.ExecuteAsync(null); await full;
            if (stopping is not null) await stopping;
            cleanup.ThrowIfFailed();
            Assert.True(fired); Assert.False(profile.IsInitializing); Assert.False(profile.IsReady);
            Assert.Equal(afterStop, notifications); Assert.Equal(0, runs.Initializations); Assert.Equal(0, runs.Reads);
            await profile.InitializeCommand.ExecuteAsync(null); Assert.Equal(0, runs.Initializations);
        }
        catch (Exception error) { first = error; }
        finally
        {
            profile.PropertyChanging -= changing; profile.PropertyChanged -= changed;
            await FinishInitializationCaseAsync(profile, runs, first, full, stopping);
        }
    }

    [AvaloniaTheory]
    [InlineData("Changing")]
    [InlineData("Changed")]
    [InlineData("SaveAvailability")]
    [InlineData("DiscardAvailability")]
    public async Task InitializationReleaseFailureKeepsTheNormallyReadProfileAndMandatoryFalse(string boundary)
    {
        var runs = new InitializationRuns(); var profile = NewInitializingProfile(runs);
        var original = new IOException("Initialization release failed");
        Task? full = null; Exception? first = null; var observed = false; var fired = false;
        Action fail = () => { if (!fired) { fired = true; throw original; } };
        PropertyChangingEventHandler changing = (_, args) =>
        { if (boundary == "Changing" && args.PropertyName == nameof(profile.IsInitializing) && runs.Reads == 1 && profile.IsInitializing) fail(); };
        PropertyChangedEventHandler changed = (_, args) =>
        { if (boundary == "Changed" && args.PropertyName == nameof(profile.IsInitializing) && runs.Reads == 1 && !profile.IsInitializing) fail(); };
        EventHandler save = (_, _) => { if (boundary == "SaveAvailability" && runs.Reads == 1 && !profile.IsInitializing) fail(); };
        EventHandler discard = (_, _) => { if (boundary == "DiscardAvailability" && runs.Reads == 1 && !profile.IsInitializing) fail(); };
        profile.PropertyChanging += changing; profile.PropertyChanged += changed;
        profile.SaveCommand.CanExecuteChanged += save; profile.DiscardCommand.CanExecuteChanged += discard;
        try
        {
            full = profile.InitializeCommand.ExecuteAsync(null);
            Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => full!)); observed = true;
            Assert.True(fired); Assert.True(profile.IsReady); Assert.False(profile.IsInitializing); Assert.False(profile.HasError);
            Assert.Equal(runs.Values[0].DisplayName, profile.DisplayName); Assert.Equal(profile.SavedDisplayName, profile.DisplayName);
            Assert.Equal(runs.Values[0].PreferredCurrency, profile.PreferredCurrency); Assert.False(profile.IsDirty);
            Assert.Equal(1, runs.Initializations); Assert.Equal(1, runs.Reads); Assert.Equal(0, runs.Saves);
            Assert.True(profile.SaveCommand.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        finally
        {
            profile.PropertyChanging -= changing; profile.PropertyChanged -= changed;
            profile.SaveCommand.CanExecuteChanged -= save; profile.DiscardCommand.CanExecuteChanged -= discard;
            await FinishInitializationCaseAsync(profile, runs, first, observed ? null : full);
        }
    }

    [AvaloniaTheory]
    [InlineData("Changed")]
    [InlineData("SaveAvailability")]
    [InlineData("DiscardAvailability")]
    public async Task ReleasedInitializationNoticesCanAdmitBWithoutAnOldTailClearingIt(string boundary)
    {
        var runs = new InitializationRuns { HoldSecond = true }; var profile = NewInitializingProfile(runs);
        Task? a = null; Task? b = null; Exception? first = null; var fired = false;
        void StartB()
        {
            if (fired || profile.IsInitializing || runs.Reads != 1) return;
            fired = true; b = profile.InitializeCommand.ExecuteAsync(null);
        }
        PropertyChangedEventHandler changed = (_, args) =>
        { if (boundary == "Changed" && args.PropertyName == nameof(profile.IsInitializing)) StartB(); };
        EventHandler save = (_, _) => { if (boundary == "SaveAvailability") StartB(); };
        EventHandler discard = (_, _) => { if (boundary == "DiscardAvailability") StartB(); };
        profile.PropertyChanged += changed; profile.SaveCommand.CanExecuteChanged += save; profile.DiscardCommand.CanExecuteChanged += discard;
        try
        {
            a = profile.InitializeCommand.ExecuteAsync(null); await a;
            await runs.Entered[1].Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(fired); Assert.NotNull(b); Assert.False(b.IsCompleted); Assert.True(profile.IsInitializing); Assert.False(profile.IsReady);
            Assert.Equal(2, runs.Initializations); Assert.Equal(2, runs.Reads); Assert.Equal(0, runs.Saves);
            Assert.Same(runs.Returned[1].Task, runs.ReadTasks[1]);
            runs.Release(1); await b;
            Assert.False(profile.IsInitializing); Assert.True(profile.IsReady); Assert.False(profile.HasError);
            Assert.Equal(runs.Values[1].DisplayName, profile.DisplayName); Assert.Equal(profile.DisplayName, profile.SavedDisplayName);
        }
        catch (Exception error) { first = error; }
        finally
        {
            profile.PropertyChanged -= changed; profile.SaveCommand.CanExecuteChanged -= save; profile.DiscardCommand.CanExecuteChanged -= discard;
            await FinishInitializationCaseAsync(profile, runs, first, a, b);
        }
    }

    [AvaloniaFact]
    public async Task PublicLoadingABAWhileAReadIsHeldCannotPublishAOrClearTheActualBRead()
    {
        var runs = new InitializationRuns { HoldFirst = true, HoldSecond = true }; var profile = NewInitializingProfile(runs);
        var originalInput = InputStamp(profile);
        Task? a = null; Task? b = null; Exception? first = null;
        try
        {
            a = profile.InitializeCommand.ExecuteAsync(null);
            await runs.Entered[0].Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            profile.IsInitializing = false;
            b = profile.InitializeCommand.ExecuteAsync(null);
            var token = await runs.Entered[1].Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(token.IsCancellationRequested); Assert.False(a.IsCompleted); Assert.False(b.IsCompleted);
            Assert.Same(runs.Returned[0].Task, runs.ReadTasks[0]); Assert.Same(runs.Returned[1].Task, runs.ReadTasks[1]);
            // A already passed the original post-database cancellation check; its exact Get may return after cancellation.
            runs.Release(0); await a;
            Assert.True(profile.IsInitializing); Assert.False(profile.IsReady); Assert.False(b.IsCompleted);
            Assert.Empty(profile.DisplayName); Assert.Empty(profile.SavedDisplayName); Assert.Same(originalInput, InputStamp(profile));
            Assert.Equal(2, runs.Initializations); Assert.Equal(2, runs.Reads); Assert.Equal(0, runs.Saves);
            runs.Release(1); await b;
            Assert.True(profile.IsReady); Assert.False(profile.IsInitializing); Assert.Equal(runs.Values[1].DisplayName, profile.DisplayName);
        }
        catch (Exception error) { first = error; }
        finally { await FinishInitializationCaseAsync(profile, runs, first, a, b); }
    }

    [AvaloniaFact]
    public async Task EqualInitializingWritesPreserveTheOriginalOpeningAndHeldReadTask()
    {
        var runs = new InitializationRuns { HoldFirst = true }; var profile = NewInitializingProfile(runs);
        Task? full = null; Exception? first = null; var opening = false; var laterNotices = 0;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (args.PropertyName != nameof(profile.IsInitializing) || profile.IsInitializing || opening) return;
            opening = true; profile.IsInitializing = false;
        };
        PropertyChangedEventHandler changed = (_, args) =>
        { if (args.PropertyName == nameof(profile.IsInitializing)) laterNotices++; };
        profile.PropertyChanging += changing; profile.PropertyChanged += changed;
        try
        {
            full = profile.InitializeCommand.ExecuteAsync(null);
            await runs.Entered[0].Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var notices = laterNotices; profile.IsInitializing = true;
            Assert.True(opening); Assert.Equal(notices, laterNotices); Assert.False(full.IsCompleted);
            Assert.Same(full, profile.InitializeCommand.ExecutionTask); Assert.Same(runs.Returned[0].Task, runs.ReadTasks[0]);
            Assert.Equal(1, runs.Initializations); Assert.Equal(1, runs.Reads); Assert.False(profile.IsReady);
            runs.Release(0); await full;
            Assert.True(profile.IsReady); Assert.False(profile.IsInitializing); Assert.Equal(runs.Values[0].DisplayName, profile.DisplayName);
        }
        catch (Exception error) { first = error; }
        finally
        {
            profile.PropertyChanging -= changing; profile.PropertyChanged -= changed;
            await FinishInitializationCaseAsync(profile, runs, first, full);
        }
    }

    [AvaloniaFact]
    public async Task InitializationOpeningAndReleaseFailuresPreserveOriginalFirstInOrder()
    {
        var runs = new InitializationRuns(); var profile = NewInitializingProfile(runs);
        var original = new IOException("Opening Changed failed"); var release = new InvalidOperationException("Release Changing failed");
        Task? full = null; Exception? first = null; var observed = false;
        PropertyChangedEventHandler changed = (_, args) =>
        { if (args.PropertyName == nameof(profile.IsInitializing) && profile.IsInitializing) throw original; };
        PropertyChangingEventHandler changing = (_, args) =>
        { if (args.PropertyName == nameof(profile.IsInitializing) && profile.IsInitializing) throw release; };
        profile.PropertyChanged += changed; profile.PropertyChanging += changing;
        try
        {
            full = profile.InitializeCommand.ExecuteAsync(null);
            var failures = await Assert.ThrowsAsync<AggregateException>(() => full!); observed = true;
            Assert.Equal(2, failures.InnerExceptions.Count); Assert.Same(original, failures.InnerExceptions[0]); Assert.Same(release, failures.InnerExceptions[1]);
            Assert.False(profile.IsInitializing); Assert.False(profile.IsReady); Assert.Equal(0, runs.Initializations); Assert.Equal(0, runs.Reads);
        }
        catch (Exception error) { first = error; }
        finally
        {
            profile.PropertyChanged -= changed; profile.PropertyChanging -= changing;
            await FinishInitializationCaseAsync(profile, runs, first, observed ? null : full);
        }
    }

    [AvaloniaTheory]
    [InlineData(nameof(LocalProfileViewModel.DisplayName))]
    [InlineData(nameof(LocalProfileViewModel.PreferredCurrency))]
    [InlineData(nameof(LocalProfileViewModel.IsDirty))]
    public async Task InitializationChangingRetirementKeepsTheNewerRawInputBeforeBackingCommit(string boundary)
    {
        var runs = new InitializationRuns { HoldFirst = true }; var profile = NewInitializingProfile(runs);
        Task? full = null; Exception? first = null; var fired = false; object? newerInput = null;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != boundary || runs.Reads != 1) return;
            fired = true;
            profile.IsInitializing = false;
            profile.DisplayName = "Newer callback draft"; profile.PreferredCurrency = Currency.EUR;
            newerInput = InputStamp(profile);
        };
        profile.PropertyChanging += changing;
        try
        {
            full = profile.InitializeCommand.ExecuteAsync(null);
            await runs.Entered[0].Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            runs.Release(0); await full;
            Assert.True(fired); Assert.NotNull(newerInput); Assert.Same(newerInput, InputStamp(profile));
            Assert.Equal("Newer callback draft", profile.DisplayName); Assert.Equal(Currency.EUR, profile.PreferredCurrency);
            Assert.False(profile.IsInitializing); Assert.False(profile.IsReady); Assert.True(profile.IsDirty);
            Assert.Equal(runs.Values[0].DisplayName, profile.SavedDisplayName);
            Assert.Equal(1, runs.Initializations); Assert.Equal(1, runs.Reads); Assert.Equal(0, runs.Saves);
            Assert.Same(runs.Returned[0].Task, runs.ReadTasks[0]);
        }
        catch (Exception error) { first = error; }
        finally
        {
            profile.PropertyChanging -= changing;
            await FinishInitializationCaseAsync(profile, runs, first, full);
        }
    }

    [AvaloniaTheory]
    [InlineData("Ready-opening")]
    [InlineData("Ready-completion")]
    [InlineData(nameof(LocalProfileViewModel.HasError))]
    [InlineData(nameof(LocalProfileViewModel.StatusMessage))]
    [InlineData(nameof(LocalProfileViewModel.SaveMessage))]
    [InlineData(nameof(LocalProfileViewModel.ValidationTarget))]
    public async Task InitializationChangingRetirementPreservesActualReadyOrOpeningFeedback(string boundary)
    {
        var runs = new InitializationRuns(); var profile = NewInitializingProfile(runs);
        profile.IsReady = boundary == "Ready-opening";
        profile.HasError = true; profile.StatusMessage = "Earlier status";
        profile.SaveMessage = "Earlier feedback"; profile.ValidationTarget = "Earlier target";
        Task? full = null; Exception? first = null; var fired = false;
        var property = boundary.StartsWith("Ready-", StringComparison.Ordinal) ? nameof(profile.IsReady) : boundary;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != property) return;
            if (boundary == "Ready-completion" && runs.Reads != 1) return;
            fired = true;
            // Opening Ready precedes the owned true write, so use a genuine unequal public ABA there too.
            profile.IsInitializing = true; profile.IsInitializing = false;
            switch (boundary)
            {
                case "Ready-opening": profile.IsReady = true; break;
                case "Ready-completion": profile.IsReady = false; break;
                case nameof(profile.HasError): profile.HasError = true; break;
                case nameof(profile.StatusMessage): profile.StatusMessage = "Newer status"; break;
                case nameof(profile.SaveMessage): profile.SaveMessage = "Newer feedback"; break;
                case nameof(profile.ValidationTarget): profile.ValidationTarget = "Newer target"; break;
            }
        };
        profile.PropertyChanging += changing;
        try
        {
            full = profile.InitializeCommand.ExecuteAsync(null); await full;
            Assert.True(fired); Assert.False(profile.IsInitializing);
            switch (boundary)
            {
                case "Ready-opening": Assert.True(profile.IsReady); break;
                case "Ready-completion": Assert.False(profile.IsReady); Assert.Equal(runs.Values[0].DisplayName, profile.DisplayName); break;
                case nameof(profile.HasError): Assert.True(profile.HasError); break;
                case nameof(profile.StatusMessage): Assert.Equal("Newer status", profile.StatusMessage); break;
                case nameof(profile.SaveMessage): Assert.Equal("Newer feedback", profile.SaveMessage); break;
                case nameof(profile.ValidationTarget): Assert.Equal("Newer target", profile.ValidationTarget); break;
            }
            Assert.Equal(boundary == "Ready-completion" ? 1 : 0, runs.Initializations);
            Assert.Equal(boundary == "Ready-completion" ? 1 : 0, runs.Reads); Assert.Equal(0, runs.Saves);
        }
        catch (Exception error) { first = error; }
        finally
        {
            profile.PropertyChanging -= changing;
            await FinishInitializationCaseAsync(profile, runs, first, full);
        }
    }

    [AvaloniaTheory]
    [InlineData(nameof(LocalProfileViewModel.StatusMessage))]
    [InlineData(nameof(LocalProfileViewModel.HasError))]
    public async Task InitializationServiceErrorFeedbackAlsoChecksOwnershipBeforeItsBackingCommit(string property)
    {
        var runs = new InitializationRuns { DatabaseFailure = new LocalStorageException("Original service refused without opening data.") };
        var profile = NewInitializingProfile(runs);
        Task? full = null; Exception? first = null; var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || runs.Initializations != 1 || args.PropertyName != property) return;
            fired = true; profile.IsInitializing = false;
            if (property == nameof(profile.StatusMessage)) profile.StatusMessage = "Newer error feedback";
            else profile.HasError = false;
        };
        profile.PropertyChanging += changing;
        try
        {
            full = profile.InitializeCommand.ExecuteAsync(null); await full;
            Assert.True(fired); Assert.False(profile.IsInitializing); Assert.False(profile.IsReady);
            if (property == nameof(profile.StatusMessage)) Assert.Equal("Newer error feedback", profile.StatusMessage);
            else Assert.False(profile.HasError);
            Assert.Equal(1, runs.Initializations); Assert.Equal(0, runs.Reads); Assert.Equal(0, runs.Saves);
        }
        catch (Exception error) { first = error; }
        finally
        {
            profile.PropertyChanging -= changing;
            await FinishInitializationCaseAsync(profile, runs, first, full);
        }
    }

    private static FormRecoverySession<LocalProfileRawForm>.OwnedInputStamp InputStamp(LocalProfileViewModel profile)
    {
        Assert.True(profile.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static LocalProfileViewModel NewInitializingProfile(InitializationRuns runs) =>
        new(new AppInfo(), runs, runs, new Accessibility(), NullLogger<LocalProfileViewModel>.Instance);

    private static async Task FinishInitializationCaseAsync(LocalProfileViewModel profile, InitializationRuns runs,
        Exception? first, params Task?[] fullTasks)
    {
        var failures = new PresentationCleanup(first);
        // Release both possible original Get producers before any full/stop/child join.
        runs.Release(0); runs.Release(1);
        var tasks = new List<Task>();
        void Add(Task? task) { if (task is not null && !tasks.Any(other => ReferenceEquals(other, task))) tasks.Add(task); }
        foreach (var task in fullTasks) Add(task);
        foreach (var task in runs.ReadTasks) Add(task);
        foreach (var task in tasks)
        {
            try { await task; }
            catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.Attempt(profile.Dispose); failures.ThrowIfFailed();
    }

    private sealed class InitializationRuns : IDatabaseInitializationService, ILocalProfileService
    {
        public bool HoldFirst { get; init; }
        public bool HoldSecond { get; init; }
        public Exception? DatabaseFailure { get; init; }
        public int Initializations { get; private set; }
        public int Reads { get; private set; }
        public int Saves { get; private set; }
        public AppProfileDto[] Values { get; } =
        [
            new(Guid.Parse("00000000-0000-0000-0000-000000009021"), "First original profile", Currency.USD, new DateTime(2026, 10, 17, 0, 0, 0, DateTimeKind.Utc)),
            new(Guid.Parse("00000000-0000-0000-0000-000000009022"), "Newer original profile", Currency.EUR, new DateTime(2026, 10, 17, 0, 0, 0, DateTimeKind.Utc))
        ];
        public TaskCompletionSource<CancellationToken>[] Entered { get; } =
        [new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously)];
        public TaskCompletionSource<AppProfileDto>[] Returned { get; } =
        [new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously)];
        public Task<AppProfileDto>?[] ReadTasks { get; } = new Task<AppProfileDto>?[2];
        public Task InitializeAsync(CancellationToken ct = default)
        { Initializations++; return DatabaseFailure is { } error ? Task.FromException(error) : Task.CompletedTask; }
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default)
        {
            var index = Reads++;
            if (index >= Values.Length) throw new InvalidOperationException("Unexpected automatic initialization replay.");
            var actual = index == 0 ? (HoldFirst ? Returned[index].Task : Task.FromResult(Values[index]))
                : HoldSecond ? Returned[index].Task : Task.FromResult(Values[index]);
            ReadTasks[index] = actual; Entered[index].TrySetResult(ct); return actual;
        }
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default)
        { Saves++; throw new InvalidOperationException("Initialization must not save a profile."); }
        public void Release(int index) => Returned[index].TrySetResult(Values[index]);
    }

    private sealed class Preferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Initialization : IDatabaseInitializationService
    {
        public bool Fail { get; set; }
        public Task InitializeAsync(CancellationToken ct = default) => Fail
            ? Task.FromException(new LocalStorageException("The key is unavailable. Your data has been kept."))
            : Task.CompletedTask;
    }
    private sealed class Profiles : ILocalProfileService
    {
        public int Reads { get; private set; }
        public Exception? SaveError { get; init; }
        private readonly AppProfileDto _profile = new(Guid.NewGuid(), "Local user", Currency.USD, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) { Reads++; return Task.FromResult(_profile); }
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) => SaveError is not null
            ? Task.FromException<AppProfileDto>(SaveError)
            : Task.FromResult(_profile with { DisplayName = displayName, PreferredCurrency = preferredCurrency });
    }
    private sealed class AppInfo : IAppInfoService
    {
        public AppStatusDto GetStatus() => new("Aquavelle", "0.1.0", "/temporary/aquavelle.db");
    }
    private sealed class Accessibility : IAccessibilityService
    {
        public double FontScale => 1.5;
        public event EventHandler? FontScaleChanged { add { } remove { } }
    }
}
