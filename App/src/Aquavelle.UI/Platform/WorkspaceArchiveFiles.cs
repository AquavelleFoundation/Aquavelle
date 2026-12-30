// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Interfaces.Platform;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using System.Runtime.ExceptionServices;

namespace Aquavelle.UI.Platform;

public sealed class WorkspaceArchiveFiles(Func<IStorageProvider?>? getStorageProvider = null) : IWorkspaceArchiveFiles, ILocalAttachmentFiles
{
    public Func<TopLevel?>? GetTopLevel { get; set; }
    private IStorageProvider? StorageProvider => getStorageProvider?.Invoke() ?? GetTopLevel?.Invoke()?.StorageProvider;
    private static readonly FilePickerFileType ArchiveType = new(Aquavelle.UI.Localization.AppText.Get("ui.aquavelle.encrypted.workspace")) { Patterns = ["*.aquavelle"] };

    public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) =>
        SaveExportAsync(encryptedArchive, WorkspaceExportKind.LocalBackup, ct);

    public async Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, WorkspaceExportKind kind, CancellationToken ct = default)
    {
        FilePickerSaveOptions pickerOptions;
        string unsupportedMessage;
        switch (kind)
        {
            case WorkspaceExportKind.LocalBackup:
                pickerOptions = new()
                {
                    Title = Aquavelle.UI.Localization.AppText.Get("ui.export.encrypted.workspace"),
                    SuggestedFileName = "Aquavelle-workspace.aquavelle",
                    FileTypeChoices = [ArchiveType]
                };
                unsupportedMessage = Aquavelle.UI.Localization.AppText.Get("ui.archive.export.requires.local.atomic.destination");
                break;
            case WorkspaceExportKind.ProtectedConnectedProject:
                var projectFileType = new FilePickerFileType(Aquavelle.UI.Localization.AppText.Get("ui.project.export.file.type"))
                {
                    Patterns = ["*.aquavelle-project"]
                };
                pickerOptions = new()
                {
                    Title = Aquavelle.UI.Localization.AppText.Get("ui.project.export.save.picker.title"),
                    SuggestedFileName = "Aquavelle-project.aquavelle-project",
                    DefaultExtension = "aquavelle-project",
                    FileTypeChoices = [projectFileType]
                };
                unsupportedMessage = Aquavelle.UI.Localization.AppText.Get("ui.project.export.requires.local.atomic.destination");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }

        var result = await SaveCompletedFileAsync(encryptedArchive, pickerOptions, unsupportedMessage, ct);
        return new(result.Saved, result.CleanupFailure);
    }

    private async Task<(bool Saved, Exception? CleanupFailure)> SaveCompletedFileAsync(Stream completedContent,
        FilePickerSaveOptions pickerOptions, string unsupportedDestinationMessage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(completedContent);
        ct.ThrowIfCancellationRequested();
        var provider = StorageProvider;
        if (provider is null || !provider.CanSave) throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.this.device.cannot.open.a.save.picker"));
        var file = await provider.SaveFilePickerAsync(pickerOptions);
        if (file is null) return (false, null);
        try
        {
            ct.ThrowIfCancellationRequested();
            var path = file.TryGetLocalPath();
            // Content/document/cloud streams have no atomic replacement contract in IStorageFile.
            // Never fall back to OpenWriteAsync: it may truncate an existing destination.
            if (path is null || !Path.IsPathFullyQualified(path) || !file.Path.IsAbsoluteUri
                || !file.Path.IsFile || file.Path.IsUnc)
                throw new NotSupportedException(unsupportedDestinationMessage);
            await SaveLocalFileAsync(path, completedContent, unsupportedDestinationMessage, ct);
        }
        catch (Exception saveFailure)
        {
            try { file.Dispose(); }
            catch (Exception cleanupFailure) { throw new AggregateException(saveFailure, cleanupFailure); }
            throw;
        }
        // Commit already succeeded. Handle release is still attempted and its original failure is
        // returned separately so the caller can report a saved archive and retain cleanup diagnostics.
        try { file.Dispose(); }
        catch (Exception cleanupFailure) { return (true, cleanupFailure); }
        return (true, null);
    }

    private static async Task SaveLocalFileAsync(string destination, Stream completedContent, string unsupportedDestinationMessage, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(destination)
            ?? throw new NotSupportedException(unsupportedDestinationMessage);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException();
        if (File.Exists(destination) && (File.GetAttributes(destination) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new NotSupportedException(unsupportedDestinationMessage);

        var temporary = Path.Combine(directory, ".aquavelle-archive-" + Guid.NewGuid().ToString("N") + ".tmp");
        var ownsTemporary = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                Options = FileOptions.Asynchronous | FileOptions.WriteThrough
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var staged = new FileStream(temporary, options);
            ownsTemporary = true;
            Exception? stageFailure = null;
            try
            {
                await completedContent.CopyToAsync(staged, ct);
                await staged.FlushAsync(ct);
                staged.Flush(flushToDisk: true);
            }
            catch (Exception failure) { stageFailure = failure; }
            // Close this same stage exactly once and retain a copy/flush failure ahead of any
            // close failure. A failed close must not reach the destination replacement.
            try { await staged.DisposeAsync(); }
            catch (Exception closeFailure)
            {
                if (stageFailure is not null) throw new AggregateException(stageFailure, closeFailure);
                throw;
            }
            if (stageFailure is not null) ExceptionDispatchInfo.Capture(stageFailure).Throw();
            ct.ThrowIfCancellationRequested();
            // The complete sibling is closed before the same-directory replacement. Do not observe
            // cancellation after this commit point or use a cross-directory copy/delete fallback.
            File.Move(temporary, destination, overwrite: true);
            ownsTemporary = false;
        }
        catch (Exception saveFailure)
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (Exception cleanupFailure) { throw new AggregateException(saveFailure, cleanupFailure); }
            }
            throw;
        }
    }

    public async Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var provider = StorageProvider;
        if (provider is null || !provider.CanOpen) throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.this.device.cannot.open.a.file.picker"));
        var files = await provider.OpenFilePickerAsync(new() { Title = Aquavelle.UI.Localization.AppText.Get("ui.open.encrypted.workspace"), AllowMultiple = false, FileTypeFilter = [ArchiveType] });
        if (files.Count == 0) return null;
        try { ct.ThrowIfCancellationRequested(); return new StorageFileStream(await files[0].OpenReadAsync(), files[0]); }
        catch (Exception bodyFailure)
        {
            try { files[0].Dispose(); }
            catch (Exception cleanupFailure) { throw new SelectedStorageInputCleanupException(files[0], bodyFailure, new[] { cleanupFailure }); }
            throw;
        }
    }

    public async Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var provider = StorageProvider;
        if (provider is null || !provider.CanOpen) throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.this.device.cannot.open.a.file.picker"));
        var files = await provider.OpenFilePickerAsync(new() { Title = Aquavelle.UI.Localization.AppText.Get("ui.choose.a.local.file"), AllowMultiple = false });
        if (files.Count == 0) return null;
        try { ct.ThrowIfCancellationRequested(); return new(files[0].Name, "application/octet-stream", await files[0].OpenReadAsync(), files[0]); }
        catch (Exception bodyFailure)
        {
            try { files[0].Dispose(); }
            catch (Exception cleanupFailure) { throw new SelectedStorageInputCleanupException(files[0], bodyFailure, new[] { cleanupFailure }); }
            throw;
        }
    }

    public async Task<string?> PickBackupFolderAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var provider = StorageProvider;
        if (provider is null || !provider.CanPickFolder) return null;
        var folders = await provider.OpenFolderPickerAsync(new()
        {
            Title = "Choose Encrypted Backup Folder",
            AllowMultiple = false,
        });
        if (folders.Count == 0) return null;
        try
        {
            ct.ThrowIfCancellationRequested();
            var path = folders[0].TryGetLocalPath();
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        finally
        {
            folders[0].Dispose();
        }
    }
    public async Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var result = await SaveCompletedFileAsync(completedContent,
            new() { Title = Aquavelle.UI.Localization.AppText.Get("ui.save.a.local.attachment"), SuggestedFileName = fileName },
            Aquavelle.UI.Localization.AppText.Get("ui.attachment.export.requires.local.atomic.destination"), ct);
        return new(result.Saved, result.CleanupFailure);
    }
}
