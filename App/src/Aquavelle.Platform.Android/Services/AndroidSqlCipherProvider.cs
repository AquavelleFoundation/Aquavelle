// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Android.Services;

// Keep the process on the official native library before any EF/SQLite connection opens.
internal static class AndroidSqlCipherProvider
{
    private static readonly Lazy<bool> Provider = new(() =>
    {
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlcipher());
        // Microsoft.Data.Sqlite's optional bundle initialization must not replace this provider.
        SQLitePCL.raw.FreezeProvider();
        return true;
    });

    public static void Initialize() => _ = Provider.Value;
}
