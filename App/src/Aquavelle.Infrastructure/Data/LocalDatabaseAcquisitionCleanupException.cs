// SPDX-License-Identifier: MPL-2.0
using System.Data.Common;

namespace Aquavelle.Infrastructure.Data;

// Acquisition failed before a context took ownership, and its one cleanup attempt
// also failed. Keep the original receiver and ordered errors for failure custody;
// holding this exception is not proof that the native connection was retired.
public sealed class LocalDatabaseAcquisitionCleanupException : AggregateException
{
    internal LocalDatabaseAcquisitionCleanupException(DbConnection connection, Exception acquisitionFailure,
        Exception cleanupFailure)
        : base("Local database acquisition and connection cleanup both failed.", acquisitionFailure, cleanupFailure)
    {
        RetainedConnection = connection;
    }

    public DbConnection RetainedConnection { get; }
    public Exception AcquisitionFailure => InnerExceptions[0];
    public Exception CleanupFailure => InnerExceptions[1];
}
