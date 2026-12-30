// SPDX-License-Identifier: MPL-2.0
using System.Runtime.ExceptionServices;

namespace Aquavelle.Infrastructure.Identity;

/// <summary>Writes an already-protected Aquavelle credential envelope; protection and provider gates belong to the caller.</summary>
public sealed class ProtectedCredentialEnvelopeWriter
{
    private readonly FileCalls _files;
    private WriteReceipt? _heldCleanup;
    internal WriteReceipt? LastWriteReceipt { get; private set; }

    public ProtectedCredentialEnvelopeWriter() : this(FileCalls.Default) { }
    internal ProtectedCredentialEnvelopeWriter(FileCalls files)
    {
        ArgumentNullException.ThrowIfNull(files); _files = files;
    }

    public async Task WriteAsync(string temporaryPath, string destinationPath, byte[] protectedEnvelope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(protectedEnvelope);
        if (_heldCleanup is { } held)
            ExceptionDispatchInfo.Capture(held.CleanupCarrier ?? held.FirstFailure!).Throw();

        var receipt = new WriteReceipt(temporaryPath, destinationPath);
        LastWriteReceipt = receipt;
        try
        {
            receipt.WriteEntered = true;
            var actual = _files.WriteAllBytesAsync(temporaryPath, protectedEnvelope, ct);
            receipt.ActualWriteTask = actual; receipt.WriteTaskReturned = true;
            await actual.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            receipt.MoveEntered = true;
            _files.Move(temporaryPath, destinationPath, true);
            receipt.MoveReturned = true; // Known original call return, not native/durable retirement.
        }
        catch (Exception bodyFailure)
        {
            receipt.BodyFailure = bodyFailure; // FIRST before the one cleanup attempt.
            DeleteTemporaryOnce(receipt);
            throw; // Original-only exception identity, stack and cancellation remain intact.
        }
        DeleteTemporaryOnce(receipt);
    }

    private void DeleteTemporaryOnce(WriteReceipt receipt)
    {
        try
        {
            // This caller-generated unique path has one owner. File.Delete also
            // returns for a missing file; File.Exists false would not prove absence.
            receipt.DeleteAttempted = true;
            _files.Delete(receipt.TemporaryPath);
            receipt.DeleteReturned = true;
        }
        catch (Exception cleanupFailure)
        {
            receipt.CleanupFailure = cleanupFailure;
            _heldCleanup = receipt; // Original facts survive even failed carrier allocation.
            var carrier = new CleanupException(receipt);
            receipt.CleanupCarrier = carrier;
            throw carrier;
        }
    }

    // Internal fault seam forwards only the original file calls, never a protector/key provider.
    internal sealed class FileCalls(Func<string, byte[], CancellationToken, Task> write,
        Action<string, string, bool> move, Action<string> delete)
    {
        internal static readonly FileCalls Default = new(WriteDefaultAsync, File.Move, File.Delete);
        internal Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken ct) => write(path, bytes, ct);
        internal void Move(string source, string destination, bool overwrite) => move(source, destination, overwrite);
        internal void Delete(string path) => delete(path);

        private static async Task WriteDefaultAsync(string path, byte[] bytes, CancellationToken ct)
        {
            if (!OperatingSystem.IsWindows())
            {
                const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                await using (var stream = new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.Create,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    Options = FileOptions.Asynchronous,
                    UnixCreateMode = OwnerReadWrite
                }))
                {
                    await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }

                File.SetUnixFileMode(path, OwnerReadWrite);
                return;
            }

            await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
        }
    }

    // No caller envelope, plaintext, credential value or key is retained/exposed by this receipt.
    internal sealed class WriteReceipt(string temporaryPath, string destinationPath)
    {
        internal string TemporaryPath { get; } = temporaryPath;
        internal string DestinationPath { get; } = destinationPath;
        internal bool WriteEntered { get; set; }
        internal bool WriteTaskReturned { get; set; }
        internal Task? ActualWriteTask { get; set; }
        internal bool MoveEntered { get; set; }
        internal bool MoveReturned { get; set; }
        internal bool DeleteAttempted { get; set; }
        internal bool DeleteReturned { get; set; }
        internal Exception? BodyFailure { get; set; }
        internal Exception? CleanupFailure { get; set; }
        internal Exception? FirstFailure => BodyFailure ?? CleanupFailure;
        internal CleanupException? CleanupCarrier { get; set; }
    }

    internal sealed class CleanupException : AggregateException
    {
        internal CleanupException(WriteReceipt receipt)
            : base("The original protected credential envelope temporary cleanup did not complete.",
                receipt.BodyFailure is { } body
                    ? new Exception[] { body, receipt.CleanupFailure! }
                    : new Exception[] { receipt.CleanupFailure! }) => Receipt = receipt;
        internal WriteReceipt Receipt { get; }
    }
}
