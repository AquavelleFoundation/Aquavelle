// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using System.Runtime.ExceptionServices;

namespace Aquavelle.Presentation.Preferences;

/// <summary>Small, independent presentation file. Never reads or changes a product database or key.</summary>
public sealed class JsonPresentationPreferenceStore(string path) : IPresentationPreferenceStore
{
    private readonly string _path = Path.GetFullPath(path);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PresentationPreferenceCleanupException? _cleanupFailure;
    public PresentationPreferenceCleanupException? CleanupFailure => Volatile.Read(ref _cleanupFailure);

    private void ThrowIfCleanupHeld()
    {
        if (CleanupFailure is { } error) ExceptionDispatchInfo.Capture(error).Throw();
    }

    public async Task<PresentationPreferences> LoadAsync(CancellationToken ct = default)
    {
        ThrowIfCleanupHeld();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfCleanupHeld();
            if (!File.Exists(_path)) return new();
            return await ReadAsync(ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default)
    {
        ThrowIfCleanupHeld();
        Validate(preferences);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        var temporaryPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Exception? failure = null;
        try
        {
            ThrowIfCleanupHeld();
            // A newer or damaged file appearing since startup is also preserved, rather than overwritten.
            if (File.Exists(_path)) await ReadAsync(ct).ConfigureAwait(false);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
            Exception? bodyFailure = null;
            try
            {
                await JsonSerializer.SerializeAsync(stream, preferences,
                    PresentationJsonContext.Default.PresentationPreferences, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception error) { bodyFailure = error; }
            await CloseOriginalStreamAsync(stream, bodyFailure, temporaryPath).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (Exception error)
            {
                var held = failure as PresentationPreferenceCleanupException;
                failure = new PresentationPreferenceCleanupException(held is null ? failure : held.OriginalBodyFailure,
                    held?.OriginalStream, held?.OriginalClose, held?.OriginalCloseTask, temporaryPath,
                    held is null ? [error] : [.. held.CleanupFailures, error], held);
                Volatile.Write(ref _cleanupFailure, (PresentationPreferenceCleanupException)failure);
            }
            finally { _gate.Release(); }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private async Task<PresentationPreferences> ReadAsync(CancellationToken ct)
    {
        var stream = File.OpenRead(_path);
        PresentationPreferences? preferences = null;
        Exception? bodyFailure = null;
        try
        {
            if (stream.Length > 4096) throw new InvalidDataException(Aquavelle.Presentation.Localization.PresentationText.Get("shared.the.appearance.file.has.been.kept.because.its.format.is.unsupported"));
            preferences = await JsonSerializer.DeserializeAsync(stream,
                PresentationJsonContext.Default.PresentationPreferences, ct).ConfigureAwait(false);
            Validate(preferences);
        }
        catch (Exception error) { bodyFailure = error; }
        await CloseOriginalStreamAsync(stream, bodyFailure, null).ConfigureAwait(false);
        return preferences!;
    }

    private async Task CloseOriginalStreamAsync(FileStream stream, Exception? bodyFailure, string? temporaryPath)
    {
        ValueTask? originalClose = null;
        Task? closeTask = null;
        try
        {
            originalClose = stream.DisposeAsync(); // Exactly one original close, never a retry.
            closeTask = originalClose.Value.AsTask();
            await closeTask.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            var held = new PresentationPreferenceCleanupException(bodyFailure, stream, originalClose,
                closeTask, temporaryPath, [error]);
            Volatile.Write(ref _cleanupFailure, held); // Strong original receiver/Task before propagation.
            throw held;
        }
        // A successful close cannot replace a prior serialize/read/flush/cancellation failure.
        if (bodyFailure is not null) ExceptionDispatchInfo.Capture(bodyFailure).Throw();
    }

    private static void Validate(PresentationPreferences? preferences)
    {
        if (preferences is null || preferences.Version != 1 || !Enum.IsDefined(preferences.Appearance)
            || !Enum.IsDefined(preferences.Material))
            throw new InvalidDataException(Aquavelle.Presentation.Localization.PresentationText.Get("shared.the.appearance.file.has.an.unsupported.format.it.has.been.kept"));
    }
}

/// <summary>Original preference cleanup is failed/unknown; this is not an ordinary session-only write refusal.</summary>
public sealed class PresentationPreferenceCleanupException : Exception
{
    public PresentationPreferenceCleanupException(Exception? originalBodyFailure, Stream? originalStream,
        ValueTask? originalClose, Task? originalCloseTask, string? temporaryPath,
        IReadOnlyList<Exception> cleanupFailures, PresentationPreferenceCleanupException? priorFailure = null)
        : base("The original appearance file cleanup did not complete.", originalBodyFailure ??
            (cleanupFailures is { Count: > 0 } ? cleanupFailures[0]
                : throw new ArgumentException("An original cleanup failure is required.", nameof(cleanupFailures))))
    {
        if (cleanupFailures.Count == 0) throw new ArgumentException("An original cleanup failure is required.", nameof(cleanupFailures));
        OriginalBodyFailure = originalBodyFailure; OriginalStream = originalStream;
        OriginalClose = originalClose; OriginalCloseTask = originalCloseTask;
        TemporaryPath = temporaryPath; PriorFailure = priorFailure;
        CleanupFailures = Array.AsReadOnly(cleanupFailures.ToArray());
        FirstFailure = originalBodyFailure ?? CleanupFailures[0];
        ErrorsInOrder = Array.AsReadOnly(originalBodyFailure is null
            ? CleanupFailures.ToArray() : new Exception[] { originalBodyFailure }.Concat(CleanupFailures).ToArray());
    }
    public Exception FirstFailure { get; }
    public Exception? OriginalBodyFailure { get; }
    public Stream? OriginalStream { get; }
    public ValueTask? OriginalClose { get; }
    public Task? OriginalCloseTask { get; }
    public string? TemporaryPath { get; }
    public PresentationPreferenceCleanupException? PriorFailure { get; }
    public IReadOnlyList<Exception> CleanupFailures { get; }
    public IReadOnlyList<Exception> ErrorsInOrder { get; }
}
