// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Infrastructure.Identity;

/// <summary>Reads and observes Aquavelle's protected envelope files without treating a failed lookup as absence.</summary>
public sealed class ProtectedCredentialEnvelopeReader
{
    private readonly Func<string, Task<byte[]>> _read;
    private readonly Func<string, FileAttributes> _attributes;
    private readonly Action<string> _delete;

    // Original platform Gates own sequencing; these facts add no admission owner.
    // An original Task can retain protected bytes. No plaintext, key, path or additional byte-result copy is stored.
    internal ReadObservation? LatestRead { get; private set; }
    internal ReadObservation? FirstFailedRead { get; private set; }
    internal PresenceObservation? LatestPresence { get; private set; }
    internal DeleteObservation? LatestDelete { get; private set; }

    public ProtectedCredentialEnvelopeReader()
        : this(path => File.ReadAllBytesAsync(path), File.GetAttributes, File.Delete) { }

    internal ProtectedCredentialEnvelopeReader(Func<string, Task<byte[]>> read,
        Func<string, FileAttributes> attributes, Action<string> delete)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(delete);
        _read = read; _attributes = attributes; _delete = delete;
    }

    public async Task<byte[]?> ReadAsync(string path)
    {
        var observation = new ReadObservation();
        LatestRead = observation;
        try
        {
            observation.Entered = true;
            var actual = _read(path);
            observation.TaskReturned = true;
            observation.OriginalTask = actual;
            if (actual is null) throw new InvalidOperationException("The protected envelope read returned no task.");
            var bytes = await actual.ConfigureAwait(false);
            if (bytes is null) throw new InvalidOperationException("The protected envelope read returned no bytes.");
            observation.BytesReturned = true;
            return bytes;
        }
        catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
        {
            // One missing lookup is not complete-profile absence or protected-use authority.
            observation.Error = missing;
            observation.AbsenceObserved = true;
            return null;
        }
        catch (Exception error)
        {
            observation.Error = error;
            FirstFailedRead ??= observation;
            throw;
        }
        finally { observation.Completed = true; }
    }

    /// <summary>Returns only an explicit missing lookup or an existing non-directory observation; other outcomes throw.</summary>
    public bool ObservePresence(string path) => ObservePresenceCore(path, allowMissingParent: true);

    /// <summary>Observes an envelope after its caller prepared the parent; a missing parent remains an error.</summary>
    /// <remarks>This selects a lookup policy, not a directory-custody or native-key guarantee.</remarks>
    public bool ObservePresenceInPreparedDirectory(string path) => ObservePresenceCore(path, allowMissingParent: false);

    private bool ObservePresenceCore(string path, bool allowMissingParent)
    {
        var observation = new PresenceObservation();
        LatestPresence = observation;
        try
        {
            observation.Entered = true;
            var attributes = _attributes(path);
            observation.AttributesReturned = true;
            if ((attributes & FileAttributes.Directory) != 0)
                throw new IOException("A directory occupies the protected credential envelope path.");
            observation.Present = true;
            return true;
        }
        catch (Exception missing) when (missing is FileNotFoundException ||
            (allowMissingParent && missing is DirectoryNotFoundException))
        {
            observation.Error = missing;
            observation.AbsenceObserved = true;
            return false;
        }
        catch (Exception error) { observation.Error = error; throw; }
        finally { observation.Completed = true; }
    }

    public bool RemoveExisting(string path)
    {
        var observation = new DeleteObservation();
        LatestDelete = observation;
        try
        {
            if (!ObservePresence(path)) return false;
            observation.Entered = true;
            _delete(path);
            observation.Returned = true;
            return true;
        }
        catch (Exception error) { observation.Error = error; throw; }
        finally { observation.Completed = true; }
    }

    internal sealed class ReadObservation
    {
        internal Task? OriginalTask;
        internal Exception? Error;
        internal bool Entered, TaskReturned, BytesReturned, AbsenceObserved, Completed;
    }
    internal sealed class PresenceObservation
    {
        internal Exception? Error;
        internal bool Entered, AttributesReturned, Present, AbsenceObserved, Completed;
    }
    internal sealed class DeleteObservation
    {
        internal Exception? Error;
        internal bool Entered, Returned, Completed;
    }
}
