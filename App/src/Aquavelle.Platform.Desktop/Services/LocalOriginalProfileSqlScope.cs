// SPDX-License-Identifier: MPL-2.0
using System.Data;
using System.Data.Common;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Services;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Profile.Desktop.Storage;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Aquavelle.Platform.Desktop.Services;

/// <summary>One actual existing-unkeyed readonly connection/transaction; not a native or domain permission issuer.</summary>
/// <remarks>
/// Construct inertly before the selected common graph; bind its same returned construction before ConstructOnce.
/// The actual common preparation callback supplies provider/instance correspondence before any SQLite constructor.
/// Calling Use corroborates the selected DATA through that same funded native graph, but does not witness this
/// connection's file handle or replace the caller's continuous namespace, provider/VFS, all-writer and recovery duties.
/// Never opens a missing/new store, migrates, checkpoints, keys, initializes schema or retires a provider.
/// </remarks>
internal sealed class LocalOriginalProfileSqlScope : IDarwinContinuingExistingUnkeyedReadOnlyStoreScope
{
    private readonly string _databasePath;
    private readonly object _instance, _providerOwner, _provider;
    private readonly ulong _bindingVersion;
    private readonly LocalOriginalProfileSqlBudget _budget;
    private int _scopeChecks, _schemaObservations, _discoveries, _captures, _verifications;
    internal OriginalBaselineStorageMember SelectedCurrentDataMember { get; }
    internal int MaximumSqlCheckAttempts { get; }
    private DarwinColdProfileConstruction? _construction;
    private SqliteConnection? _connection;
    private SqliteTransaction? _transaction;
    private bool _prepareEntered, _prepared, _returned, _returnClaimed;
    private bool _connectionConstructionEntered, _connectionConstructionReturned, _openEntered, _openReturned;
    private bool _transactionConstructionEntered, _transactionConstructionReturned;
    private bool _rollbackEntered, _transactionDisposeEntered, _closeEntered, _connectionDisposeEntered;
    private bool _rollbackReturned, _transactionDisposeReturned, _closeReturned, _connectionDisposeReturned;
    private Exception? _rollbackError, _transactionDisposeError, _closeError, _connectionDisposeError;
    private int _operation, _operationThread;
    private bool _callback, _checking, _observing;
    private Exception? _firstBody, _currentReentry;
    private Task? _failedReturnTask;
    private (int Device, ulong Inode, string CanonicalParentDirectory)? _expectedHostFileIdentity;
    private LocalOriginalSqlHandleObservation? _openedHandleObservation;
    internal Exception? OriginalBodyFirst => _firstBody;
    internal LocalOriginalSqlHandleObservation? OpenedHandleObservation => _openedHandleObservation;
    internal bool OriginalConnectionConstructionEntered => _connectionConstructionEntered;
    internal bool OriginalConnectionConstructionReturned => _connectionConstructionReturned;
    internal bool OriginalOpenEntered => _openEntered;
    internal bool OriginalOpenReturned => _openReturned;
    internal bool OriginalTransactionConstructionEntered => _transactionConstructionEntered;
    internal bool OriginalTransactionConstructionReturned => _transactionConstructionReturned;
    internal Task? OriginalFailedReturnTask => _failedReturnTask;
    internal bool OriginalRollbackEntered => _rollbackEntered;
    internal bool OriginalTransactionDisposeEntered => _transactionDisposeEntered;
    internal bool OriginalCloseEntered => _closeEntered;
    internal bool OriginalConnectionDisposeEntered => _connectionDisposeEntered;
    // These report only a normal synchronous return or the exact thrown object, never physical/native settlement.
    // False with no error stays unobserved for a not-entered or unknown-prefix path.
    internal bool OriginalRollbackReturned => _rollbackReturned;
    internal Exception? OriginalRollbackError => _rollbackError;
    internal bool OriginalTransactionDisposeReturned => _transactionDisposeReturned;
    internal Exception? OriginalTransactionDisposeError => _transactionDisposeError;
    internal bool OriginalCloseReturned => _closeReturned;
    internal Exception? OriginalCloseError => _closeError;
    internal bool OriginalConnectionDisposeReturned => _connectionDisposeReturned;
    internal Exception? OriginalConnectionDisposeError => _connectionDisposeError;
    internal DbConnection? OriginalConnection => _connection;
    internal DbTransaction? OriginalTransaction => _transaction;

    internal LocalOriginalProfileSqlScope(LocalStorageIdentity selectedIdentity,
        object sameInstance, ulong sameBindingVersion, object sameProviderOwner, object sameProvider,
        OriginalBaselineStorageMember selectedCurrentDataMember, LocalOriginalProfileSqlBudget actualBudget)
    {
        ArgumentNullException.ThrowIfNull(selectedIdentity); ArgumentNullException.ThrowIfNull(sameInstance);
        ArgumentNullException.ThrowIfNull(sameProviderOwner); ArgumentNullException.ThrowIfNull(sameProvider);
        ArgumentNullException.ThrowIfNull(selectedCurrentDataMember);
        if (sameBindingVersion == 0 || actualBudget.MaximumSqlChecks <= 0 || !Path.IsPathFullyQualified(selectedIdentity.DatabasePath) ||
            selectedCurrentDataMember.Kind != OriginalBaselineMemberKind.CurrentData ||
            selectedCurrentDataMember.AbsencePolicy != OriginalBaselineAbsencePolicy.RefuseMissing ||
            selectedCurrentDataMember.SingleLeaf != Path.GetFileName(selectedIdentity.DatabasePath))
            throw new ArgumentException("Select the actual existing Aquavelle DATA member and original funded SQL call graph.");
        _databasePath = selectedIdentity.DatabasePath; _instance = sameInstance; _bindingVersion = sameBindingVersion;
        _providerOwner = sameProviderOwner; _provider = sameProvider;
        SelectedCurrentDataMember = selectedCurrentDataMember; _budget = actualBudget; MaximumSqlCheckAttempts = actualBudget.MaximumSqlChecks;
    }
    internal void BindOriginalConstructionOnce(DarwinColdProfileConstruction sameReturnedConstruction)
    {
        ArgumentNullException.ThrowIfNull(sameReturnedConstruction);
        if (_construction is not null || _prepareEntered || _returnClaimed) throw new InvalidOperationException("The original SQL construction was already selected.");
        _construction = sameReturnedConstruction; // Inert reception, never permission to Open.
    }
    internal void BindExpectedHostFileIdentityOnce(int device, ulong inode, string canonicalParentDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalParentDirectory);
        if (_expectedHostFileIdentity is not null || _prepareEntered || _returnClaimed)
            throw new InvalidOperationException("The expected host SQL file identity was already bound.");
        _expectedHostFileIdentity = (device, inode, canonicalParentDirectory);
    }
    public object OriginalOwnerFrame => Construction;
    private DarwinColdProfileConstruction Construction => _construction ?? throw new InvalidOperationException("The same original SQL construction was not received.");

    public void PrepareOriginalExistingUnkeyedReadOnlyStoreOnce(object sameOwner, object sameInstance,
        ulong sameVersion, object sameProviderOwner, object sameProvider)
    {
        Enter();
        try
        {
            if (_prepareEntered || _returnClaimed) throw new InvalidOperationException("Original SQL preparation cannot replay.");
            _prepareEntered = true;
            if (!ReferenceEquals(sameOwner, Construction) || !ReferenceEquals(sameInstance, _instance) || sameVersion != _bindingVersion ||
                !ReferenceEquals(sameProviderOwner, _providerOwner) || !ReferenceEquals(sameProvider, _provider))
                throw new InvalidOperationException("The original SQL/provider operands differ.");
            CheckUse(false); // Before even connection-string construction; no caller policy default.
            var text = new SqliteConnectionStringBuilder { DataSource = _databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
            CheckUse(false); // Before SqliteConnection's constructor/type initializer, which may initialize native SQLite.
            _connectionConstructionEntered = true;
            _connection = new SqliteConnection(text); // Retain actual receiver before Open or any later check.
            _connectionConstructionReturned = true;
            CheckUse(false);
            _openEntered = true;
            _connection.Open(); // Actual synchronous existing-only open; no Task.Run or asynchronous loan.
            _openReturned = true;
            CheckUse(false);
            _openedHandleObservation = VerifyOpenedHandleCorrespondence(
                _connection,
                _databasePath,
                SelectedCurrentDataMember.SingleLeaf,
                _expectedHostFileIdentity);
            _transactionConstructionEntered = true;
            _transaction = _connection.BeginTransaction(deferred: true);
            _transactionConstructionReturned = true;
            CheckUse(false); RequireResource(); _prepared = true;
        }
        catch (Exception error) { Remember(error); throw; }
        finally { Exit(); }
    }

    public void InvokeOriginalConsistentDiscovery(Action original) => Borrow(() =>
    { if (++_discoveries != 1) throw new InvalidOperationException("Original SQL discovery cannot replay."); original(); });
    public void InvokeOriginalConsistentCapture(Action original) => Borrow(() =>
    { if (++_captures != 1) throw new InvalidOperationException("Original SQL capture cannot replay."); original(); });
    public void InvokeOriginalBeforeMigrationCheck(Action original) => Borrow(() =>
    { if (++_verifications > _budget.MaximumVerifications) throw new InvalidOperationException("The original SQL verification budget is exhausted."); original(); });
    private void Borrow(Action original)
    {
        ArgumentNullException.ThrowIfNull(original); Enter();
        try
        {
            CheckUse(); _callback = true;
            try { original(); }
            finally { _callback = false; }
            CheckUse(); // A swallowed callback reentry failure still refuses the encompassing loan.
        }
        catch (Exception error) { Remember(error); throw; }
        finally { Exit(); }
    }
    public void CheckOriginalContinuingScope()
    {
        if (Interlocked.Increment(ref _scopeChecks) > _budget.MaximumScopeChecks)
        { var error = new InvalidOperationException("The original bounded SQL scope-check graph is exhausted."); Remember(error); throw error; }
        if (InsideOriginalCallback()) { CheckUse(); return; }
        Borrow(static () => { });
    }
    internal StartupDisposition ObserveOriginalNonMigratingSchema()
    {
        if (Interlocked.Increment(ref _schemaObservations) > _budget.MaximumSchemaObservations)
        { var error = new InvalidOperationException("The original bounded schema-observation graph is exhausted."); Remember(error); throw error; }
        StartupDisposition result = StartupDisposition.RefusedOrUnknown;
        void Observe()
        {
            if (_observing) RefuseReentry();
            _observing = true;
            try { CheckUse(); result = LocalDatabaseSchemaObserver.ObserveOriginalExistingProfile(_connection!, _transaction!); CheckUse(); }
            catch (Exception error) { Remember(error); throw; }
            finally { _observing = false; }
        }
        if (InsideOriginalCallback()) Observe(); else Borrow(Observe);
        return result; // A fresh actual synchronous observation, not a cached Current certificate.
    }
    private bool InsideOriginalCallback() => Volatile.Read(ref _operation) != 0 && _callback &&
        _operationThread == Environment.CurrentManagedThreadId && !_checking;
    private void CheckUse(bool requirePrepared = true)
    {
        if (_checking) RefuseReentry();
        _checking = true;
        try
        {
            if (Volatile.Read(ref _firstBody) is { } first) ExceptionDispatchInfo.Capture(first).Throw();
            if (_returnClaimed || _returned || requirePrepared && !_prepared) throw new InvalidOperationException("The original readonly SQL loan is not live.");
            if (requirePrepared) RequireResource();
            Construction.CheckOriginalReadOnlySqlUse(this);
            if (Volatile.Read(ref _currentReentry) is { } reentry) ExceptionDispatchInfo.Capture(reentry).Throw();
        }
        catch (Exception error) { Remember(error); throw; }
        finally { _checking = false; }
    }
    private void RequireResource()
    {
        if (_connection?.State != ConnectionState.Open || _transaction is null || !ReferenceEquals(_transaction.Connection, _connection))
            throw new InvalidOperationException("The same original SQL connection/transaction is unavailable.");
        if (_openedHandleObservation is { } captured)
        {
            VerifyOpenedHandleCorrespondence(
                _connection,
                _databasePath,
                SelectedCurrentDataMember.SingleLeaf,
                (captured.FileDevice, captured.FileInode, captured.CanonicalParentPath),
                captured);
        }
    }

    internal static LocalOriginalSqlHandleObservation VerifyOpenedHandleCorrespondence(
        SqliteConnection connection,
        string expectedDatabasePath,
        string expectedLeafName,
        (int Device, ulong Inode, string CanonicalParentDirectory)? expectedHostFileIdentity = null,
        LocalOriginalSqlHandleObservation? priorCaptured = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != ConnectionState.Open || connection.Handle is not { IsInvalid: false } handle)
            throw new InvalidOperationException("The original SQLite native handle is not open.");

        var readOnlyState = raw.sqlite3_db_readonly(handle, "main");
        if (readOnlyState != 1)
            throw new InvalidOperationException($"Expected a strictly read-only SQLite main handle (sqlite3_db_readonly={readOnlyState}).");

        var dbFilename = raw.sqlite3_db_filename(handle, "main").utf8_to_string();
        if (string.IsNullOrWhiteSpace(dbFilename) || !Path.IsPathFullyQualified(dbFilename) ||
            string.Equals(dbFilename, ":memory:", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The opened SQLite main handle does not correspond to a concrete rooted file.");

        if (!string.Equals(Path.GetFileName(dbFilename), expectedLeafName, StringComparison.Ordinal) ||
            !string.Equals(Path.GetFileName(expectedDatabasePath), expectedLeafName, StringComparison.Ordinal))
            throw new InvalidOperationException("The opened SQLite database leaf name does not match the selected CurrentData member.");

        if (priorCaptured is { } previous &&
            !string.Equals(previous.MainDatabaseFilename, dbFilename, StringComparison.Ordinal))
            throw new InvalidOperationException("The SQLite main handle database filename drifted during the loan.");

        if (OperatingSystem.IsMacOS())
        {
            var observedFromHandlePath = DarwinHandleInspection.InspectRegularFileNoFollow(dbFilename);
            var observedFromExpectedPath = DarwinHandleInspection.InspectRegularFileNoFollow(expectedDatabasePath);
            if (observedFromHandlePath.Device != observedFromExpectedPath.Device ||
                observedFromHandlePath.Inode != observedFromExpectedPath.Inode ||
                !string.Equals(observedFromHandlePath.CanonicalPath, observedFromExpectedPath.CanonicalPath, StringComparison.Ordinal))
                throw new InvalidOperationException("The opened SQLite handle path and host database target do not correspond to the same Darwin file identity.");

            var parentPath = Path.GetDirectoryName(observedFromHandlePath.CanonicalPath)
                ?? throw new InvalidOperationException("The SQLite database file has no parent directory.");
            var observedParent = DarwinHandleInspection.InspectDirectoryNoFollow(parentPath);
            if (expectedHostFileIdentity is { } expectedHost)
            {
                if (observedFromHandlePath.Device != expectedHost.Device ||
                    observedFromHandlePath.Inode != expectedHost.Inode ||
                    !string.Equals(observedParent.CanonicalPath, expectedHost.CanonicalParentDirectory, StringComparison.Ordinal))
                    throw new InvalidOperationException("The opened SQLite file/parent identity no longer matches the host/bootstrap inode correspondence.");
            }

            if (priorCaptured is { } captured &&
                (observedParent.Device != captured.ParentDevice || observedParent.Inode != captured.ParentInode))
                throw new InvalidOperationException("The SQLite database parent directory inode drifted during the loan.");

            return new LocalOriginalSqlHandleObservation(
                dbFilename,
                readOnlyState,
                observedFromHandlePath.Device,
                observedFromHandlePath.Inode,
                observedFromHandlePath.CanonicalPath,
                observedParent.Device,
                observedParent.Inode,
                observedParent.CanonicalPath);
        }

        var fullDb = Path.GetFullPath(dbFilename);
        var fullExpected = Path.GetFullPath(expectedDatabasePath);
        if (!string.Equals(fullDb, fullExpected, StringComparison.Ordinal))
            throw new InvalidOperationException("The opened SQLite handle path does not match the selected target path.");
        return new LocalOriginalSqlHandleObservation(
            dbFilename,
            readOnlyState,
            0,
            0,
            fullDb,
            0,
            0,
            Path.GetDirectoryName(fullDb) ?? string.Empty);
    }

    internal static (int Device, ulong Inode, string CanonicalParentDirectory) InspectDarwinHostFileIdentity(string filePath)
    {
        if (!OperatingSystem.IsMacOS())
        {
            var full = Path.GetFullPath(filePath);
            return (0, 0, Path.GetDirectoryName(full) ?? string.Empty);
        }
        var file = DarwinHandleInspection.InspectRegularFileNoFollow(filePath);
        var parentPath = Path.GetDirectoryName(file.CanonicalPath)
            ?? throw new InvalidOperationException("The SQLite database file has no parent directory.");
        var parent = DarwinHandleInspection.InspectDirectoryNoFollow(parentPath);
        return (file.Device, file.Inode, parent.CanonicalPath);
    }

    private static class DarwinHandleInspection
    {
        private const int O_RDONLY = 0;
        private const int O_NOFOLLOW = 256;
        private const int F_GETPATH = 50;
        private const int MaxPathLen = 1024;
        private const ushort ModeTypeMask = 0xF000;
        private const ushort ModeRegularFile = 0x8000;
        private const ushort ModeDirectory = 0x4000;

        [StructLayout(LayoutKind.Explicit, Size = 144)]
        private struct DarwinStat64
        {
            [FieldOffset(0)] public int st_dev;
            [FieldOffset(4)] public ushort st_mode;
            [FieldOffset(6)] public ushort st_nlink;
            [FieldOffset(8)] public ulong st_ino;
            [FieldOffset(96)] public long st_size;
        }

        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "open", SetLastError = true)]
        private static extern int OpenPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int oflag);

        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "fstat", SetLastError = true)]
        private static extern int FStat(int fd, out DarwinStat64 buf);

        // macOS arm64 passes variadic '...' arguments (fcntl's 3rd arg) on the stack rather than x2;
        // padding the remaining x2..x7 register slots places buffer at [sp + 0].
        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "fcntl", SetLastError = true)]
        private static extern int FcntlGetPathArm64(
            int fd, int cmd, nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, byte[] buffer);

        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "fcntl", SetLastError = true)]
        private static extern int FcntlGetPathX64(int fd, int cmd, byte[] buffer);

        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "close", SetLastError = true)]
        private static extern int CloseFd(int fd);

        internal readonly record struct DescriptorFacts(int Device, ulong Inode, string CanonicalPath);

        internal static DescriptorFacts InspectRegularFileNoFollow(string path) =>
            InspectNoFollow(path, ModeRegularFile, "regular database file");

        internal static DescriptorFacts InspectDirectoryNoFollow(string path) =>
            InspectNoFollow(path, ModeDirectory, "database parent directory");

        private static DescriptorFacts InspectNoFollow(string path, ushort expectedType, string description)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new InvalidOperationException($"The {description} path must be fully qualified.");

            var fd = OpenPath(path, O_RDONLY | O_NOFOLLOW);
            if (fd < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                throw new InvalidOperationException($"Failed to open {description} '{path}' with O_NOFOLLOW (errno={errno}).");
            }

            try
            {
                if (FStat(fd, out var stat) != 0)
                {
                    var errno = Marshal.GetLastPInvokeError();
                    throw new InvalidOperationException($"fstat failed for {description} (errno={errno}).");
                }

                if ((stat.st_mode & ModeTypeMask) != expectedType)
                    throw new InvalidOperationException($"The {description} descriptor did not match expected POSIX mode.");

                var buffer = new byte[MaxPathLen];
                var fcntlResult = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                    ? FcntlGetPathArm64(fd, F_GETPATH, 0, 0, 0, 0, 0, 0, buffer)
                    : FcntlGetPathX64(fd, F_GETPATH, buffer);
                if (fcntlResult == -1)
                {
                    var errno = Marshal.GetLastPInvokeError();
                    throw new InvalidOperationException($"fcntl(F_GETPATH) failed for {description} (errno={errno}).");
                }

                var nulIndex = Array.IndexOf(buffer, (byte)0);
                var len = nulIndex >= 0 ? nulIndex : buffer.Length;
                var canonical = new UTF8Encoding(false, true).GetString(buffer, 0, len);
                if (string.IsNullOrWhiteSpace(canonical))
                    throw new InvalidOperationException($"fcntl(F_GETPATH) returned an empty path for {description}.");

                return new DescriptorFacts(stat.st_dev, stat.st_ino, canonical);
            }
            finally
            {
                _ = CloseFd(fd);
            }
        }
    }
    private void Enter()
    {
        if (Interlocked.CompareExchange(ref _operation, 1, 0) != 0) RefuseReentry();
        _operationThread = Environment.CurrentManagedThreadId; _currentReentry = null;
    }
    private void Exit() { _operationThread = 0; Volatile.Write(ref _operation, 0); }
    private void RefuseReentry()
    {
        var error = new InvalidOperationException("The original synchronous SQL callback cannot reenter this operation.");
        Interlocked.CompareExchange(ref _currentReentry, error, null); Remember(error); throw error;
    }
    private void Remember(Exception error) => Interlocked.CompareExchange(ref _firstBody, error, null);

    public void ReturnOriginalBaselineReadUseOnce()
    {
        Enter();
        try { AdmitReturn(); ReturnResources(); }
        finally { Exit(); }
    }
    internal Task ReturnKnownFailedSqlPartialsOnceAsync(Exception originalFirst)
    {
        ArgumentNullException.ThrowIfNull(originalFirst); Enter();
        try
        {
            if (_failedReturnTask is { } same) return same; // Same actually received cleanup producer, never retry.
            Remember(originalFirst); AdmitReturn();
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _failedReturnTask = completion.Task; // Retain before actual cleanup effects.
            try { ReturnResources(); completion.SetResult(); }
            catch (Exception actual) { completion.SetException(actual); }
            return _failedReturnTask;
        }
        finally { Exit(); }
    }
    private void AdmitReturn()
    {
        if (_returnClaimed) throw new InvalidOperationException("Original SQL resource return cannot replay.");
        // Admission and actual context check precede the once reservation. A rejected nested Return cannot consume it.
        Construction.CheckOriginalReadOnlySqlCleanup(this);
        if (Volatile.Read(ref _currentReentry) is { } reentry) ExceptionDispatchInfo.Capture(reentry).Throw();
        _returnClaimed = true;
    }
    private void ReturnResources()
    {
        var originalBodyFirst = Volatile.Read(ref _firstBody);
        var failures = new List<Exception>();
        bool RetainedReentry()
        {
            if (Volatile.Read(ref _currentReentry) is not { } reentry) return false;
            if (!failures.Any(error => ReferenceEquals(error, reentry))) failures.Add(reentry);
            return true;
        }
        bool Context()
        {
            if (RetainedReentry()) return false; // Pure refusal, no additional public/native attempt.
            try
            {
                Construction.CheckOriginalReadOnlySqlCleanup(this);
                return !RetainedReentry();
            }
            catch (Exception error) { RetainedReentry(); failures.Add(error); return false; }
        }
        void Stage(Action original, ref bool returned, ref Exception? stageError)
        {
            Exception? returnedError = null;
            try { original(); returned = true; } catch (Exception error) { stageError = returnedError = error; }
            // A callback's swallowed refusal precedes a later error thrown by that same stage.
            RetainedReentry();
            if (returnedError is not null) failures.Add(returnedError);
        }
        // Five maximum checks total on either exclusive return path. Each actual cleanup effect is entered at most once.
        if (_transaction is { } transaction)
        {
            if (!Context()) { ThrowFailures(); return; }
            _rollbackEntered = true; Stage(transaction.Rollback, ref _rollbackReturned, ref _rollbackError);
            if (!Context()) { ThrowFailures(); return; }
            _transactionDisposeEntered = true; Stage(transaction.Dispose, ref _transactionDisposeReturned, ref _transactionDisposeError);
        }
        if (_connection is { } connection)
        {
            if (!Context()) { ThrowFailures(); return; }
            _closeEntered = true; Stage(connection.Close, ref _closeReturned, ref _closeError);
            if (!Context()) { ThrowFailures(); return; }
            _connectionDisposeEntered = true; Stage(connection.Dispose, ref _connectionDisposeReturned, ref _connectionDisposeError);
        }
        if (_connectionConstructionEntered && !_connectionConstructionReturned ||
            _transactionConstructionEntered && !_transactionConstructionReturned)
            failures.Add(new InvalidOperationException("An entered SQL constructor did not return its original receiver; known cleanup is not complete-resource evidence."));
        RetainedReentry(); // Includes the final Component.Disposed callback, even when it swallowed its refusal.
        if (failures.Count == 0) _returned = true;
        ThrowFailures();
        void ThrowFailures()
        {
            if (failures.Count != 0) throw new OriginalSqlResourceCleanupException(this, _connection, _transaction, originalBodyFirst, failures);
        }
    }

    internal sealed class OriginalSqlResourceCleanupException : AggregateException
    {
        internal LocalOriginalProfileSqlScope OriginalScope { get; }
        internal DbConnection? OriginalConnection { get; }
        internal DbTransaction? OriginalTransaction { get; }
        internal Exception? OriginalBodyFirst { get; }
        internal OriginalSqlResourceCleanupException(LocalOriginalProfileSqlScope scope, DbConnection? connection,
            DbTransaction? transaction, Exception? first, IReadOnlyList<Exception> failures)
            : base("Original SQL resource return retained failures; no physical settlement is inferred.",
                first is null ? failures : new[] { first }.Concat(failures))
        { OriginalScope = scope; OriginalConnection = connection; OriginalTransaction = transaction; OriginalBodyFirst = first; }
    }
}

/// <summary>Inert finite funding derived from this adapter's reached original call graph, never authority.</summary>
/// <remarks>
/// The caller supplies the SAME selected source bounds and its actual finite protected-provider checks P and
/// independent schema observations S. P is not guessed from a path or reference count: its original bounded
/// provider/census workflow must be funded separately. Unsupported extra calls refuse; no live budget grows.
/// </remarks>
internal readonly record struct LocalOriginalSqlHandleObservation(
    string MainDatabaseFilename,
    int MainReadOnlyState,
    int FileDevice,
    ulong FileInode,
    string CanonicalFilePath,
    int ParentDevice,
    ulong ParentInode,
    string CanonicalParentPath);

internal readonly struct LocalOriginalProfileSqlBudget
{
    internal int MaximumVerifications { get; }
    internal int MaximumScopeChecks { get; }
    internal int MaximumSchemaObservations { get; }
    internal int MaximumSqlChecks { get; }
    internal LocalOriginalProfileSqlBudget(OriginalBaselineLimits sameBaselineLimits,
        OriginalBaselineDiscoveryLimits sameDiscoveryLimits, int actualMaximumProtectedProviderChecks,
        int actualMaximumIndependentSchemaObservations)
    {
        if (actualMaximumProtectedProviderChecks < 0 || actualMaximumIndependentSchemaObservations < 0)
            throw new ArgumentOutOfRangeException(nameof(actualMaximumProtectedProviderChecks));
        var v = sameBaselineLimits.MaximumResultReaders;
        var c = Math.Max(sameBaselineLimits.MaximumContributions, sameDiscoveryLimits.MaximumContributions);
        if (v < 1 || c < 0) throw new ArgumentException("The actual original capture limits are required.");
        MaximumVerifications = v;
        // Core discovery2 + native discovery2 + Core capture1 + name census1 + final publication1;
        // contribution before/after2C + verificationV + actual additional protected-provider calls P.
        MaximumScopeChecks = checked(7 + 2 * c + v + actualMaximumProtectedProviderChecks);
        // Native finish + Core capture + each verification; S separately selected standalone observations.
        MaximumSchemaObservations = checked(2 + v + actualMaximumIndependentSchemaObservations);
        // Prepare5; discovery/capture/verification loan before+after; each scope check <=2;
        // nested schema observer2, independent schema observer4; either exclusive return <=5.
        MaximumSqlChecks = checked(5 + 2 * (2 + v) + 2 * MaximumScopeChecks +
            2 * (2 + v) + 4 * actualMaximumIndependentSchemaObservations + 5);
    }
}
