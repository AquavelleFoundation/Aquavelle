// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.Services;

public static class DatabasePathProvider
{
    public static string GetDefaultDatabasePath() => LocalStorageIdentity.Default.DatabasePath;
}
