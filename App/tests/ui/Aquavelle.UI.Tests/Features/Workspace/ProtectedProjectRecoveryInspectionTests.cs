// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Assistant.Core;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Archives;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Design;

namespace Aquavelle.UI.Tests.Features.Workspace;

public sealed class ProtectedProjectRecoveryInspectionTests
{
    private static byte[] EncryptOpaqueV1(ReadOnlySpan<byte> plaintext, string password)
    {
        var op = new PasswordContainerOperation(
            PasswordContainerProfile.OpaqueV1,
            ProjectSnapshotInspector.MaximumUtf8Bytes,
            new OperationLocalExceptionKeeper());
        return op.Protect(plaintext, Encoding.UTF8.GetBytes(password));
    }

    private static byte[] EncryptLegacyAqvback1(ReadOnlySpan<byte> plaintext, string password)
    {
        var op = new PasswordContainerOperation(
            PasswordContainerProfile.LegacyAqvback1,
            ProjectSnapshotInspector.MaximumUtf8Bytes,
            new OperationLocalExceptionKeeper());
        return op.Protect(plaintext, Encoding.UTF8.GetBytes(password));
    }

    [Fact]
    public async Task ValidOpaqueV1RoundtripPopulatesProtectedDisplayClearsPasswordAndLeavesPlaintextAndAqvback1Untouched()
    {
        const string password = "  exact protected project pass বাংলা  ";
        var wire = EncryptOpaqueV1(LocalProjectSnapshotInspectionTests.ProducerBytes(), password);
        var stream = new NonSeekableInput(wire);
        var files = new AttachmentPicker(stream, "my-project.aquavelle-project");
        var archives = new UnusedArchiveOwner();

        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            Password = "unchanged aqvback1 recovery password",
            ProtectedProjectPassword = password
        };

        var original = vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null);
        await original;

        var work = Assert.IsType<SelectedStorageInputUse>(vm.SelectedInputWork);
        Assert.Same(original, vm.InspectProtectedProjectSnapshotCommand.ExecutionTask);
        Assert.True(work.ReadTask!.IsCompletedSuccessfully);
        Assert.True(work.UseTask!.IsCompletedSuccessfully);
        Assert.True(work.CloseAttempted);
        Assert.True(work.CloseReturned);
        Assert.Same(work.ActualReturnedValue, vm.ProtectedProjectInspection);
        Assert.True(vm.HasProtectedProjectInspection);
        Assert.Equal("my-project.aquavelle-project", vm.ProtectedProjectInspectionFileName);
        Assert.Equal("حديقة", vm.ProtectedProjectInspection!.ClaimedProjectName);
        Assert.Contains(LocaleRules.IsolateDisplaySegment("حديقة"), vm.ProtectedProjectClaimedNameLine);
        Assert.Contains(LocaleRules.IsolateDisplaySegment("my-project.aquavelle-project"), vm.ProtectedProjectSelectedFileLine);
        Assert.Equal(1, vm.ProtectedProjectInspection.TaskCount);
        Assert.Equal(1, vm.ProtectedProjectInspection.ObservationCount);
        Assert.Equal(1, vm.ProtectedProjectInspection.AttachmentMetadataCount);
        Assert.Equal(AppText.Get("ui.project.inspection.protected.received"), vm.Message);

        // Password cleared on success; AQVBACK1 and plaintext R1064 inspection stay completely independent.
        Assert.Empty(vm.ProtectedProjectPassword);
        Assert.Equal("unchanged aqvback1 recovery password", vm.Password);
        Assert.False(vm.HasSnapshotInspection);
        Assert.False(vm.HasPreview);
        Assert.False(vm.IsBusy);
        Assert.Equal(1, stream.Closes);
        Assert.True(stream.EofObserved);
        Assert.Equal(0, archives.Calls);
        Assert.Equal(1, files.Picks);
    }

    [Fact]
    public async Task LegacyAqvback1FileWithSamePasswordIsStrictlyRefused()
    {
        const string password = "same-password-legacy-format";
        var wire = EncryptLegacyAqvback1(LocalProjectSnapshotInspectionTests.ProducerBytes(), password);
        var stream = new NonSeekableInput(wire);
        var files = new AttachmentPicker(stream, "legacy.aquavelle");
        var archives = new UnusedArchiveOwner();

        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            ProtectedProjectPassword = password
        };

        await Assert.ThrowsAsync<FormatException>(() => vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null));
        Assert.False(vm.HasProtectedProjectInspection);
        Assert.Equal(AppText.Get("ui.project.inspection.protected.unsupported.format"), vm.Message);
        Assert.Equal(password, vm.ProtectedProjectPassword);
        Assert.False(vm.IsBusy);
        Assert.Equal(1, stream.Closes);
    }

    [Theory]
    [InlineData("wrong-password")]
    [InlineData("tamper-tag")]
    [InlineData("tamper-header")]
    [InlineData("tamper-magic")]
    [InlineData("truncated")]
    [InlineData("trailing")]
    public async Task WrongPasswordAndTamperedOrMalformedContainersRefuseWithoutPublishing(string defect)
    {
        const string correctPassword = "valid-container-password";
        var wire = EncryptOpaqueV1(LocalProjectSnapshotInspectionTests.ProducerBytes(), correctPassword);
        var attemptPassword = defect == "wrong-password" ? "wrong-container-password" : correctPassword;

        switch (defect)
        {
            case "tamper-tag":
                wire[40] ^= 0xFF;
                break;
            case "tamper-header":
                wire[8] ^= 0xFF; // salt/AAD byte
                break;
            case "tamper-magic":
                wire[0] ^= 0xFF;
                break;
            case "truncated":
                wire = wire[..55];
                break;
            case "trailing":
                wire = [.. wire, 0x00];
                break;
        }

        var stream = new NonSeekableInput(wire);
        var files = new AttachmentPicker(stream, "tampered.aquavelle-project");
        var archives = new UnusedArchiveOwner();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            ProtectedProjectPassword = attemptPassword
        };

        if (defect is "tamper-magic" or "truncated" or "trailing")
        {
            await Assert.ThrowsAsync<FormatException>(() => vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null));
            Assert.Equal(AppText.Get("ui.project.inspection.protected.unsupported.format"), vm.Message);
        }
        else
        {
            await Assert.ThrowsAnyAsync<CryptographicException>(() => vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null));
            Assert.Equal(AppText.Get("ui.project.inspection.protected.authentication.failed"), vm.Message);
        }

        Assert.False(vm.HasProtectedProjectInspection);
        Assert.Equal(attemptPassword, vm.ProtectedProjectPassword);
        Assert.False(vm.IsBusy);
        Assert.Equal(1, stream.Closes);
    }

    [Fact]
    public async Task DecryptedInvalidPayloadSchemaRefusesCleanly()
    {
        const string password = "valid-password";
        var wire = EncryptOpaqueV1("{\"not\":\"schema1\"}"u8, password);
        var stream = new NonSeekableInput(wire);
        var files = new AttachmentPicker(stream, "bad-payload.aquavelle-project");
        var archives = new UnusedArchiveOwner();

        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            ProtectedProjectPassword = password
        };

        await Assert.ThrowsAsync<InvalidDataException>(() => vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null));
        Assert.False(vm.HasProtectedProjectInspection);
        Assert.Equal(AppText.Get("ui.project.inspection.protected.invalid.payload"), vm.Message);
        Assert.Equal(password, vm.ProtectedProjectPassword);
        Assert.Equal(1, stream.Closes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NonseekableWireLimitAllowsExact2MiBPlus56AndRefusesPlus1BeforeEofOrKdf(bool extra)
    {
        const string password = "limit-test-password";
        var plaintext = new byte[ProjectSnapshotInspector.MaximumUtf8Bytes];
        Array.Fill(plaintext, (byte)' ');
        LocalProjectSnapshotInspectionTests.ProducerBytes().CopyTo(plaintext, 0);
        var wire = EncryptOpaqueV1(plaintext, password);
        Assert.Equal(ProjectSnapshotInspector.MaximumUtf8Bytes + PasswordContainerFormat.OverheadBytes, wire.Length);

        if (extra) wire = [.. wire, 0x00];
        var stream = new NonSeekableInput(wire);
        var files = new AttachmentPicker(stream, "limit.aquavelle-project");
        var archives = new UnusedArchiveOwner();

        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            ProtectedProjectPassword = password
        };

        var original = vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null);
        if (extra)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => original);
            Assert.False(vm.HasProtectedProjectInspection);
            Assert.False(stream.EofObserved);
            Assert.Null(vm.LastProtectedProjectInspection?.ContainerOperation);
            Assert.Equal(AppText.Get("ui.project.inspection.protected.too.large"), vm.Message);
            Assert.Equal(password, vm.ProtectedProjectPassword);
        }
        else
        {
            await original;
            Assert.True(vm.HasProtectedProjectInspection);
            Assert.True(stream.EofObserved);
            Assert.Empty(vm.ProtectedProjectPassword);
        }
        Assert.Equal(1, stream.Closes);
        Assert.False(vm.IsBusy);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("null")]
    [InlineData("too-long-4097")]
    [InlineData("too-long-utf8")]
    [InlineData("lone-surrogate")]
    public async Task InvalidPasswordRefusesBeforePickerAndPreservesInput(string kind)
    {
        var password = kind switch
        {
            "empty" => "",
            "null" => null!,
            "too-long-4097" => new string('a', 4097),
            "too-long-utf8" => new string('界', 1366),
            _ => "bad\uD800pair"
        };
        var stream = new NonSeekableInput([1, 2, 3]);
        var files = new AttachmentPicker(stream, "unused.aquavelle-project");
        var archives = new UnusedArchiveOwner();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            ProtectedProjectPassword = password
        };

        await Assert.ThrowsAnyAsync<ArgumentException>(() => vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null));
        Assert.Equal(0, files.Picks);
        Assert.Equal(0, stream.Closes);
        Assert.False(vm.HasProtectedProjectInspection);
        Assert.False(vm.IsBusy);
        var expectedKey = kind switch
        {
            "empty" or "null" => "ui.project.inspection.protected.password.required",
            "too-long-4097" or "too-long-utf8" => "ui.project.inspection.protected.password.too.long",
            _ => "ui.project.inspection.protected.password.invalid"
        };
        Assert.Equal(AppText.Get(expectedKey), vm.Message);
    }

    [Fact]
    public async Task Max4096Utf8PasswordSucceedsRoundtrip()
    {
        var password = new string('é', 2048); // exactly 4096 UTF-8 bytes
        var wire = EncryptOpaqueV1(LocalProjectSnapshotInspectionTests.ProducerBytes(), password);
        var files = new AttachmentPicker(new NonSeekableInput(wire), "utf8-4096.aquavelle-project");
        var archives = new UnusedArchiveOwner();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            ProtectedProjectPassword = password
        };

        await vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null);
        Assert.True(vm.HasProtectedProjectInspection);
        Assert.Empty(vm.ProtectedProjectPassword);
    }

    [Fact]
    public async Task PickerCancelClearsPriorProtectedDisplayAndPreservesPassword()
    {
        const string password = "keep-this-password";
        var wire = EncryptOpaqueV1(LocalProjectSnapshotInspectionTests.ProducerBytes(), password);
        var files = new AttachmentPicker(new NonSeekableInput(wire), "first.aquavelle-project");
        var archives = new UnusedArchiveOwner();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            ProtectedProjectPassword = password
        };

        await vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null);
        Assert.True(vm.HasProtectedProjectInspection);

        vm.ProtectedProjectPassword = password;
        files.NextStream = null;
        await vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null);

        Assert.False(vm.HasProtectedProjectInspection);
        Assert.Equal(string.Empty, vm.ProtectedProjectInspectionFileName);
        Assert.Equal(password, vm.ProtectedProjectPassword);
        Assert.Equal(AppText.Get("ui.project.inspection.protected.cancelled"), vm.Message);
        Assert.Equal(2, files.Picks);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task OrderedReadAndCloseFailuresPreserveOrderAndBlockFurtherPicks()
    {
        var readError = new IOException("synthetic read error");
        var closeError = new IOException("synthetic close error");
        var stream = new NonSeekableInput(EncryptOpaqueV1(LocalProjectSnapshotInspectionTests.ProducerBytes(), "pw"))
        {
            ReadFailure = readError,
            CloseFailure = closeError
        };
        var files = new AttachmentPicker(stream, "broken.aquavelle-project");
        var archives = new UnusedArchiveOwner();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            ProtectedProjectPassword = "pw"
        };

        var thrown = await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(
            () => vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null));
        var work = Assert.IsType<SelectedStorageInputUse>(vm.SelectedInputWork);
        Assert.Same(readError, work.FirstFailure);
        Assert.Same(readError, thrown.BodyFailure);
        Assert.Same(closeError, Assert.Single(thrown.CleanupFailures));
        Assert.Same(readError, vm.LastProtectedProjectInspection?.Keeper.FirstFailure);
        Assert.False(vm.HasProtectedProjectInspection);
        Assert.False(vm.IsBusy);
        Assert.Equal(AppText.Get("ui.project.inspection.protected.failed"), vm.Message);

        // Held unknown cleanup blocks another picker across both inspection commands.
        Assert.Same(thrown, await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(
            () => vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null)));
        Assert.Same(thrown, await Assert.ThrowsAsync<SelectedStorageInputCleanupException>(
            () => vm.InspectProjectSnapshotCommand.ExecuteAsync(null)));
        Assert.Equal(1, files.Picks);
        Assert.Equal(1, stream.Closes);
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("cancel-restore")]
    [InlineData("stop")]
    [InlineData("dispose")]
    public async Task PendingReadRetirementClearsProtectedPasswordAndDisplayAndClosesHandleWithoutLateReport(string retirement)
    {
        const string password = "pending-read-password";
        var wire = EncryptOpaqueV1(LocalProjectSnapshotInspectionTests.ProducerBytes(), password);
        var stream = new NonSeekableInput(wire) { Hold = true };
        var files = new AttachmentPicker(stream, "held.aquavelle-project");
        var archives = new UnusedArchiveOwner();
        using var vm = new WorkspaceRecoveryViewModel(archives, archives, files)
        {
            ProtectedProjectPassword = password
        };

        Task? original = null;
        Task? stop = null;
        Exception? first = null;
        var failures = new PresentationCleanup();
        try
        {
            original = vm.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null);
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.IsType<SelectedStorageInputUse>(vm.SelectedInputWork);
            Assert.False(original.IsCompleted);

            if (retirement == "clear") vm.ClearProtectedProjectInspectionCommand.Execute(null);
            else if (retirement == "cancel-restore") vm.CancelRestoreCommand.Execute(null);
            else if (retirement == "stop") { stop = vm.BeginStop(failures); Assert.False(stop.IsCompleted); }
            else vm.Dispose();

            Assert.Empty(vm.ProtectedProjectPassword);
            Assert.False(vm.HasProtectedProjectInspection);
            Assert.False(original.IsCompleted);

            stream.Release.TrySetResult();
            if (retirement is "clear" or "cancel-restore") await original;
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => original);

            if (stop is not null) await stop;
            failures.ThrowIfFailed();

            Assert.Empty(vm.ProtectedProjectPassword);
            Assert.False(vm.HasProtectedProjectInspection);
            Assert.Equal(1, stream.Closes);
            Assert.True(work.CloseReturned);
        }
        catch (Exception error) { first = error; }
        finally
        {
            stream.Release.TrySetResult();
            var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            foreach (var pending in new[] { original, stop })
            {
                if (pending is null) continue;
                try { await pending; }
                catch (OperationCanceledException) when (retirement is "stop" or "dispose") { }
                catch (Exception error) { if (!ReferenceEquals(error, first)) cleanup.Attempt(() => throw error); }
            }
            cleanup.ThrowIfFailed();
        }
    }

    [Fact]
    public async Task ClearDuringPublicationChangingRefusesOldDisplayAndObserverFailureStillReleasesBusy()
    {
        const string password = "pub-password";
        var wire = EncryptOpaqueV1(LocalProjectSnapshotInspectionTests.ProducerBytes(), password);
        var archives = new UnusedArchiveOwner();

        using var vmClear = new WorkspaceRecoveryViewModel(archives, archives, new AttachmentPicker(new NonSeekableInput(wire), "aba.aquavelle-project"))
        {
            ProtectedProjectPassword = password
        };
        vmClear.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName == nameof(vmClear.ProtectedProjectInspection))
                vmClear.ClearProtectedProjectInspectionCommand.Execute(null);
        };
        await vmClear.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null);
        Assert.False(vmClear.HasProtectedProjectInspection);
        Assert.Empty(vmClear.ProtectedProjectPassword);
        Assert.NotNull(vmClear.SelectedInputWork!.ActualReturnedValue);
        Assert.True(vmClear.SelectedInputWork.CloseReturned);
        Assert.False(vmClear.IsBusy);

        var throwErr = new IOException("publication observer failure");
        using var vmThrow = new WorkspaceRecoveryViewModel(archives, archives, new AttachmentPicker(new NonSeekableInput(wire), "err.aquavelle-project"))
        {
            ProtectedProjectPassword = password
        };
        vmThrow.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vmThrow.ProtectedProjectInspection) && vmThrow.HasProtectedProjectInspection)
                throw throwErr;
        };
        Assert.Same(throwErr, await Assert.ThrowsAsync<IOException>(() => vmThrow.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null)));
        Assert.IsType<ProjectSnapshotInspection>(vmThrow.SelectedInputWork!.ActualReturnedValue);
        Assert.True(vmThrow.SelectedInputWork.CloseReturned);
        Assert.False(vmThrow.HasProtectedProjectInspection);
        Assert.False(vmThrow.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(390, 1)]
    [InlineData(390, 3)]
    [InlineData(1100, 1)]
    public async Task HeadlessUiProtectedProjectInspectionSupportsAccessiblePasswordFieldAndFitsViewport(double width, double fontScale)
    {
        const string password = "  ui-inspection-password  ";
        var wire = EncryptOpaqueV1(LocalProjectSnapshotInspectionTests.ProducerBytes(), password);
        var files = new AttachmentPicker(new NonSeekableInput(wire), "protected-ui.aquavelle-project");
        var archives = new UnusedArchiveOwner();
        var vm = new WorkspaceRecoveryViewModel(archives, archives, files) { Password = "keep aqvback1 separate" };
        var model = new TestShellModel(vm, fontScale);
        var shell = new WorkspaceShell();
        var window = new Window { Width = width, Height = 900, Content = shell };
        Task? execution = null;
        Exception? first = null;
        try
        {
            shell.PublishSource(model, moduleViewFactory: ViewLocator.CreateOwnedModule);
            window.Show();
            Settle(window);

            var view = shell.GetVisualDescendants().OfType<WorkspaceRecoveryView>().Single();
            var scroller = shell.FindControl<ScrollViewer>("ContentScroller")!;
            var field = Assert.IsType<PasswordField>(view.FindControl<PasswordField>("ProtectedProjectPasswordField"));
            var inspectBtn = Assert.IsType<Button>(view.FindControl<Button>("InspectProtectedProjectSnapshotAction"));
            var clearBtn = Assert.IsType<Button>(view.FindControl<Button>("ClearProtectedProjectInspectionAction"));
            var panel = Assert.IsType<StackPanel>(view.FindControl<StackPanel>("ProtectedProjectInspectionPanel"));

            var oldSlot = Assert.IsType<PresentationCommandSlot>(inspectBtn.Command);
            Assert.IsType<PresentationCommandSlot>(clearBtn.Command);
            Assert.Null(inspectBtn.CommandParameter);
            Assert.Null(clearBtn.CommandParameter);
            Assert.Contains(view.GetCommandTargetDeclarations(),
                d => ReferenceEquals(d.Target, inspectBtn) && ReferenceEquals(d.ReadCommand(vm), vm.InspectProtectedProjectSnapshotCommand));
            Assert.Contains(view.GetCommandTargetDeclarations(),
                d => ReferenceEquals(d.Target, clearBtn) && ReferenceEquals(d.ReadCommand(vm), vm.ClearProtectedProjectInspectionCommand));

            Assert.True(field.AllowReveal);
            Assert.False(field.IsRevealed);
            Assert.Equal('•', field.EffectivePasswordChar);
            var inputBox = field.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PART_TextBox");
            var revealToggle = field.GetVisualDescendants().OfType<ToggleButton>().Single(t => t.Name == "PART_RevealToggle");
            Assert.Equal(0, inputBox.MaxLength);
            Assert.Equal(AppText.Get("ui.project.inspection.protected.password.label"), AutomationProperties.GetName(inputBox));
            Assert.Equal(AppText.Get("ui.project.inspection.protected.password.reveal"), AutomationProperties.GetName(revealToggle));
            Assert.True(revealToggle.MinWidth >= DesignMetrics.MinTouchSize);
            Assert.True(revealToggle.MinHeight >= DesignMetrics.MinTouchSize);

            Assert.False(panel.IsVisible);
            AssertWithinHorizontalViewport(field, scroller);
            if (fontScale == 1)
            {
                AssertWithinHorizontalViewport(inspectBtn, scroller);
                AssertWithinHorizontalViewport(clearBtn, scroller);
            }

            // >4096-byte UI input passes straight to EncodePassword without cap and refuses cleanly.
            inputBox.Text = new string('z', 4097);
            Settle(window);
            inspectBtn.BringIntoView();
            Settle(window);
            new ButtonAutomationPeer(inspectBtn).Invoke();
            execution = Assert.IsAssignableFrom<Task>(vm.InspectProtectedProjectSnapshotCommand.ExecutionTask);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => execution);
            execution = null;
            Settle(window);
            Assert.Equal(AppText.Get("ui.project.inspection.protected.password.too.long"), vm.Message);
            Assert.Equal(0, files.Picks);

            // Reveal toggle + valid password + inspect via ButtonAutomationPeer.
            revealToggle.IsChecked = true;
            Settle(window);
            Assert.Equal('\0', field.EffectivePasswordChar);
            Assert.Equal(AppText.Get("ui.project.inspection.protected.password.hide"), AutomationProperties.GetName(revealToggle));

            inputBox.Text = password;
            Settle(window);
            new ButtonAutomationPeer(inspectBtn).Invoke();
            execution = Assert.IsAssignableFrom<Task>(vm.InspectProtectedProjectSnapshotCommand.ExecutionTask);
            await execution;
            execution = null;
            Settle(window);

            Assert.True(vm.HasProtectedProjectInspection);
            Assert.True(panel.IsVisible);
            Assert.Empty(vm.ProtectedProjectPassword);
            Assert.Equal("keep aqvback1 separate", vm.Password);
            Assert.False(vm.HasSnapshotInspection);
            Assert.Contains(LocaleRules.IsolateDisplaySegment("حديقة"), vm.ProtectedProjectClaimedNameLine);
            AssertWithinHorizontalViewport(panel, scroller);

            clearBtn.BringIntoView();
            Settle(window);
            new ButtonAutomationPeer(clearBtn).Invoke();
            Settle(window);
            Assert.False(vm.HasProtectedProjectInspection);
            Assert.False(panel.IsVisible);
            Assert.Equal(AppText.Get("ui.project.inspection.protected.cleared"), vm.Message);

            // Module switch ABA retires old slot.
            model.SelectedModule = model.Modules[1];
            Settle(window);
            Assert.False(oldSlot.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        finally
        {
            var failures = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            if (execution is not null)
            {
                try { await execution; }
                catch (Exception error) { failures.Attempt(() => throw error); }
            }
            failures.Attempt(window.Close);
            failures.Attempt(model.Dispose);
            failures.Attempt(vm.Dispose);
            failures.ThrowIfFailed();
        }
    }

    private static void AssertWithinHorizontalViewport(Control control, Control viewport)
    {
        var point = control.TranslatePoint(default, viewport)
            ?? throw new InvalidOperationException("The control is detached.");
        Assert.InRange(point.X, -1, viewport.Bounds.Width);
        Assert.InRange(point.X + control.Bounds.Width, 0, viewport.Bounds.Width + 1);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class TestShellModel : WorkspaceShellViewModel
    {
        internal TestShellModel(WorkspaceRecoveryViewModel recovery, double fontScale)
            : base(new AppearanceViewModel(new NullPreferences(), new ManualVisualEnvironment()))
        {
            BodyFontSize = DesignMetrics.FontBody * fontScale;
            Modules =
            [
                new("recovery", "Recovery", "Synthetic memory only", recovery, "project"),
                new("other", "Other", "Other original", new TextBlock { Text = "Other" }, "home")
            ];
            Assistant = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([])));
            SelectedModule = Modules[0];
        }
        public override string ProductLabel => "Protected recovery inspection test";
        public override string ContextLabel => "Memory only";
    }

    private sealed class NullPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences value, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class AttachmentPicker(NonSeekableInput? stream, string name) : ILocalAttachmentFiles
    {
        internal NonSeekableInput? NextStream { get; set; } = stream;
        internal int Picks { get; private set; }
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
        {
            Picks++;
            return Task.FromResult(NextStream is { } s ? new ChosenAttachment(name, "application/octet-stream", s) : null);
        }
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class NonSeekableInput(byte[] bytes) : Stream
    {
        private int _position;
        internal bool Hold { get; init; }
        internal Exception? ReadFailure { get; init; }
        internal Exception? CloseFailure { get; init; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Closes { get; private set; }
        internal bool EofObserved { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => new(ReadCore(buffer, ct));
        private async Task<int> ReadCore(Memory<byte> buffer, CancellationToken ct)
        {
            Entered.TrySetResult();
            if (Hold) await Release.Task;
            ct.ThrowIfCancellationRequested();
            if (ReadFailure is { } first) throw first;
            var count = Math.Min(buffer.Length, bytes.Length - _position);
            bytes.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            if (count == 0) EofObserved = true;
            return count;
        }
        public override ValueTask DisposeAsync()
        {
            Closes++;
            return CloseFailure is { } error ? new(Task.FromException(error)) : ValueTask.CompletedTask;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [AvaloniaFact]
    public async Task CloudProjectsExportToDiskAndWorkspaceRecoveryInspectionRoundtripWrongPasswordAndTamperE2E()
    {
        const string exactPassword = "  exact café 🪴 বাংলা export pass  ";
        const string preservedAqvback1Password = "unchanged aqvback1 recovery password";
        var tempDir = Path.Combine(Path.GetTempPath(), "Aquavelle-e2e-protected-" + Guid.NewGuid().ToString("N"));
        var diskPath = Path.Combine(tempDir, "exported-project.aquavelle-project");

        E2eGateway? gateway = null;
        CloudSessionViewModel? session = null;
        CloudProjectsViewModel? projectsVm = null;
        WorkspaceRecoveryViewModel? recovery = null;

        try
        {
            Directory.CreateDirectory(tempDir);
            var clock = new E2eClock();
            gateway = new E2eGateway();
            session = new CloudSessionViewModel(
                new E2eAuthorization(clock),
                Path.Combine(tempDir, "gateway.json"),
                uri => new HttpClient(gateway) { BaseAddress = uri },
                clock)
            {
                Gateway = "https://gateway.example/",
                Issuer = "https://gateway.example",
                ClientId = "native",
                RedirectUri = "http://127.0.0.1:54123/oauth/callback"
            };
            await session.ConfigureCommand.ExecuteAsync(null);
            await session.SignInCommand.ExecuteAsync(null);
            Assert.True(session.IsSignedIn);

            var profileId = session.CurrentProfile!.Id;
            var accountId = session.Account!.AccountId;
            var mediaId = Guid.NewGuid();
            var observedAt = new DateTimeOffset(2026, 12, 14, 18, 0, 0, TimeSpan.Zero);
            var project = new ProjectDto(
                Guid.NewGuid(),
                profileId,
                "Reef Habitat — حديقة 🌊",
                "Real-disk cross-VM protected export fixture",
                "Private notes",
                "Private plan",
                "en",
                19,
                observedAt,
                [
                    new(Guid.NewGuid(), "Calibrate salinity probe", false),
                    new(Guid.NewGuid(), "Inspect return pump", true)
                ],
                [new(Guid.NewGuid(), "Salinity", 34.75, "ppt", "Morning refractometer", observedAt)],
                [
                    new MediaDto
                    {
                        Id = mediaId,
                        Revision = 3,
                        FileName = "coral-tank.png",
                        ContentType = "image/png",
                        SizeBytes = 4096,
                        Status = "ready"
                    }
                ]);

            var exportMedia = new ProjectExportMediaDto(mediaId, 3, 2, "coral-tank.png", "image/png", 4096, "ready");
            var preview = new ProjectExportPreviewDto(
                profileId, project.Id, project.Revision, project.UpdatedAtUtc,
                project.Tasks.Length, project.Observations.Length, [exportMedia], false);
            var snapshot = new ProjectExportSnapshotDto(
                ProjectSnapshotInspector.Format,
                1,
                accountId,
                profileId,
                project.Id,
                project.Revision,
                project.UpdatedAtUtc,
                observedAt.AddMinutes(2),
                new(project.Name, project.Description, project.Notes, project.Plan, project.Language,
                    project.Tasks, project.Observations, [exportMedia]),
                new(true, true, true, true, false, false, false, false));

            gateway.Route = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == $"/api/v1/app-services/projects/{project.Id:D}/export-scope")
                    return Task.FromResult(JsonResponse(preview, PlatformJsonContext.Default.ProjectExportPreviewDto));
                if (path == $"/api/v1/app-services/projects/{project.Id:D}/export-snapshot")
                    return Task.FromResult(JsonResponse(snapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto));
                return null;
            };

            var storageFile = new RealDiskStorageFile(diskPath);
            var storageProvider = new RealDiskStorageProvider(storageFile.AsStorageFile());
            var diskArchiveFiles = new WorkspaceArchiveFiles(() => storageProvider.AsStorageProvider());

            projectsVm = new CloudProjectsViewModel(
                session,
                new AppLocaleService(Path.Combine(tempDir, "locale.json")),
                new UnusedAttachmentFiles(),
                diskArchiveFiles);
            projectsVm.Projects.Add(project);
            projectsVm.Selected = project;
            projectsVm.ProtectedExportPassword = exactPassword;

            await projectsVm.ExportProtectedProjectCommand.ExecuteAsync(null);

            Assert.Equal(AppText.Get("ui.project.export.protected.saved"), projectsVm.Status);
            Assert.Empty(projectsVm.ProtectedExportPassword);
            Assert.False(projectsVm.IsBusy);
            Assert.Equal(1, storageProvider.SavePickerCalls);
            Assert.NotNull(storageProvider.LastSaveOptions);
            Assert.Equal("Aquavelle-project.aquavelle-project", storageProvider.LastSaveOptions!.SuggestedFileName);
            Assert.Equal("aquavelle-project", storageProvider.LastSaveOptions.DefaultExtension);
            Assert.Equal(["*.aquavelle-project"], Assert.Single(storageProvider.LastSaveOptions.FileTypeChoices!).Patterns);
            Assert.Equal(0, storageFile.WriteOpens);
            Assert.Equal(1, storageFile.Disposals);
            Assert.True(File.Exists(diskPath));
            Assert.Equal([diskPath], Directory.GetFiles(tempDir, "*.aquavelle-project"));

            var diskBytes = File.ReadAllBytes(diskPath);
            Assert.True(diskBytes.Length > PasswordContainerFormat.OverheadBytes);
            Assert.StartsWith("INNVOPA1", Encoding.ASCII.GetString(diskBytes, 0, 8), StringComparison.Ordinal);

            var archives = new UnusedArchiveOwner();
            recovery = new WorkspaceRecoveryViewModel(archives, archives, diskArchiveFiles)
            {
                Password = preservedAqvback1Password
            };

            // 1. Wrong (whitespace-trimmed) password refuses cleanly without mutating state or leaking data.
            var trimmedPassword = exactPassword.Trim();
            recovery.ProtectedProjectPassword = trimmedPassword;
            await Assert.ThrowsAnyAsync<CryptographicException>(() => recovery.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null));
            Assert.False(recovery.HasProtectedProjectInspection);
            Assert.Null(recovery.ProtectedProjectInspection);
            Assert.Equal(string.Empty, recovery.ProtectedProjectInspectionFileName);
            Assert.Equal(string.Empty, recovery.ProtectedProjectClaimedNameLine);
            Assert.Equal(string.Empty, recovery.ProtectedProjectClaimedIdLine);
            Assert.Equal(AppText.Get("ui.project.inspection.protected.authentication.failed"), recovery.Message);
            Assert.DoesNotContain(project.Name, recovery.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(project.Id.ToString(), recovery.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(trimmedPassword, recovery.ProtectedProjectPassword);
            Assert.Equal(preservedAqvback1Password, recovery.Password);
            Assert.False(recovery.HasSnapshotInspection);
            Assert.False(recovery.HasPreview);
            Assert.False(recovery.IsBusy);
            Assert.Equal(0, archives.Calls);

            // 2. Exact untrimmed Unicode password reads real disk .aquavelle-project file and matches all claims.
            recovery.ProtectedProjectPassword = exactPassword;
            await recovery.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null);
            Assert.True(recovery.HasProtectedProjectInspection);
            Assert.NotNull(recovery.ProtectedProjectInspection);
            Assert.Equal("exported-project.aquavelle-project", recovery.ProtectedProjectInspectionFileName);
            Assert.Equal(project.Id, recovery.ProtectedProjectInspection!.ClaimedProjectId);
            Assert.Equal(project.Name, recovery.ProtectedProjectInspection.ClaimedProjectName);
            Assert.Equal(project.Revision, recovery.ProtectedProjectInspection.ClaimedRevision);
            Assert.Equal(2, recovery.ProtectedProjectInspection.TaskCount);
            Assert.Equal(1, recovery.ProtectedProjectInspection.ObservationCount);
            Assert.Equal(1, recovery.ProtectedProjectInspection.AttachmentMetadataCount);
            Assert.Contains(LocaleRules.IsolateDisplaySegment(project.Name), recovery.ProtectedProjectClaimedNameLine, StringComparison.Ordinal);
            Assert.Contains(project.Id.ToString(), recovery.ProtectedProjectClaimedIdLine, StringComparison.Ordinal);
            Assert.Equal(AppText.Get("ui.project.inspection.protected.received"), recovery.Message);
            Assert.Empty(recovery.ProtectedProjectPassword);
            Assert.Equal(preservedAqvback1Password, recovery.Password);
            Assert.False(recovery.HasSnapshotInspection);
            Assert.False(recovery.HasPreview);
            Assert.False(recovery.IsBusy);
            Assert.Equal(0, archives.Calls);

            // 3. Single-byte ciphertext tamper in the disk file refuses cleanly without leaking data.
            diskBytes[PasswordContainerFormat.OverheadBytes] ^= 0x01;
            File.WriteAllBytes(diskPath, diskBytes);

            recovery.ProtectedProjectPassword = exactPassword;
            await Assert.ThrowsAnyAsync<CryptographicException>(() => recovery.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null));
            Assert.False(recovery.HasProtectedProjectInspection);
            Assert.Null(recovery.ProtectedProjectInspection);
            Assert.Equal(string.Empty, recovery.ProtectedProjectInspectionFileName);
            Assert.Equal(string.Empty, recovery.ProtectedProjectClaimedNameLine);
            Assert.Equal(string.Empty, recovery.ProtectedProjectClaimedIdLine);
            Assert.Equal(AppText.Get("ui.project.inspection.protected.authentication.failed"), recovery.Message);
            Assert.DoesNotContain(project.Name, recovery.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(project.Id.ToString(), recovery.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(exactPassword, recovery.ProtectedProjectPassword);
            Assert.Equal(preservedAqvback1Password, recovery.Password);
            Assert.False(recovery.HasSnapshotInspection);
            Assert.False(recovery.HasPreview);
            Assert.False(recovery.IsBusy);
            Assert.Equal(0, archives.Calls);

            Assert.Equal(3, storageProvider.OpenPickerCalls);
            Assert.Equal(3, storageFile.ReadOpens);
            Assert.Equal(4, storageFile.Disposals);
        }
        finally
        {
            try { recovery?.Dispose(); }
            finally
            {
                try { projectsVm?.Dispose(); }
                finally
                {
                    try { session?.Dispose(); }
                    finally
                    {
                        try { gateway?.Dispose(); }
                        finally
                        {
                            if (Directory.Exists(tempDir))
                                Directory.Delete(tempDir, recursive: true);
                        }
                    }
                }
            }
        }

        Assert.False(Directory.Exists(tempDir));
        Assert.False(File.Exists(diskPath));
    }

    private static HttpResponseMessage JsonResponse<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, typeInfo), Encoding.UTF8, "application/json")
        };

    private sealed class E2eClock : TimeProvider
    {
        private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class E2eAuthorization(E2eClock clock) : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) =>
            Task.FromResult(new CloudSessionTokens("initial", "refresh", clock.GetUtcNow().AddMinutes(10)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) =>
            Task.FromResult(new CloudSessionTokens("renewed", "rotated", clock.GetUtcNow().AddMinutes(10)));
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class E2eGateway : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>?>? Route { get; set; }
        private readonly AccountDto _account = new()
        {
            AccountId = Guid.NewGuid(),
            DisplayName = "Exporter",
            Permissions = [],
            FamilyPolicy = new() { IsMinor = false, CanPublish = true, HostedAiEligible = true },
            Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Personal" }]
        };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Route?.Invoke(request, ct) is { } routed) return routed;
            if (request.RequestUri!.AbsolutePath.EndsWith("/revoke", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(_account, PlatformJsonContext.Default.AccountDto), Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class UnusedAttachmentFiles : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class RealDiskStorageFile(string localPath)
    {
        public IStorageFile AsStorageFile() => StorageTestProxy.Wrap<IStorageFile>(this);
        public string Name => System.IO.Path.GetFileName(localPath);
        public Uri Path => new(localPath);
        public bool CanBookmark => false;
        public int WriteOpens { get; private set; }
        public int ReadOpens { get; private set; }
        public int Disposals { get; private set; }
        public Task<Stream> OpenWriteAsync() { WriteOpens++; throw new InvalidOperationException("Must not open directly."); }
        public Task<Stream> OpenReadAsync()
        {
            ReadOpens++;
            return Task.FromResult<Stream>(File.OpenRead(localPath));
        }
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
        public void Dispose() { Disposals++; }
    }

    private sealed class RealDiskStorageProvider(IStorageFile file)
    {
        public IStorageProvider AsStorageProvider() => StorageTestProxy.Wrap<IStorageProvider>(this);
        public int SavePickerCalls { get; private set; }
        public int OpenPickerCalls { get; private set; }
        public FilePickerSaveOptions? LastSaveOptions { get; private set; }
        public bool CanSave => true;
        public bool CanOpen => true;
        public bool CanPickFolder => false;
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options)
        {
            SavePickerCalls++;
            LastSaveOptions = options;
            return Task.FromResult<IStorageFile?>(file);
        }
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options)
        {
            OpenPickerCalls++;
            return Task.FromResult<IReadOnlyList<IStorageFile>>([file]);
        }
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri path) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri path) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder folder) => throw new NotSupportedException();
    }

    private sealed class UnusedArchiveOwner : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        internal int Calls { get; private set; }
        private Exception WrongPath() { Calls++; return new InvalidOperationException("Protected project inspection must not touch AQVBACK1."); }
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => throw WrongPath();
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw WrongPath();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw WrongPath();
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) => throw WrongPath();
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => throw WrongPath();
    }
}
