// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces.Platform;
using Foundation;
using Security;
using System.Text;

namespace Aquavelle.Platform.iOS.Services;

public sealed class IosSecureStorageService : ISecureStorageService
{
    private const string ServiceName = "com.innvt.aquavelle.local-storage";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<string?> GetAsync(string key)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var query = CreateQuery(key);
            using var data = SecKeyChain.QueryAsData(query, false, out var status);
            if (status == SecStatusCode.ItemNotFound)
                return null;
            RequireSuccess(status);
            return data is null ? throw new LocalStorageException(Aquavelle.UI.Localization.AppText.Get("ui.native.the.saved.device.key.is.unavailable")) : Encoding.UTF8.GetString(data.ToArray());
        }
        finally { Gate.Release(); }
    }

    public async Task SetAsync(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var query = CreateQuery(key);
            using var data = NSData.FromString(value, NSStringEncoding.UTF8);
            using var update = new SecRecord { ValueData = data };
            var status = SecKeyChain.Update(query, update);
            if (status == SecStatusCode.ItemNotFound)
            {
                query.ValueData = data;
                query.Accessible = SecAccessible.AfterFirstUnlockThisDeviceOnly;
                status = SecKeyChain.Add(query);
            }
            RequireSuccess(status);
        }
        finally { Gate.Release(); }
    }

    public async Task<bool> RemoveAsync(string key)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var query = CreateQuery(key);
            var status = SecKeyChain.Remove(query);
            if (status == SecStatusCode.ItemNotFound)
                return false;
            RequireSuccess(status);
            return true;
        }
        finally { Gate.Release(); }
    }

    private static SecRecord CreateQuery(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new SecRecord(SecKind.GenericPassword) { Service = ServiceName, Account = key, Synchronizable = false };
    }

    private static void RequireSuccess(SecStatusCode status)
    {
        if (status != SecStatusCode.Success)
            throw new LocalStorageException(status switch
            {
                SecStatusCode.MissingEntitlement => Aquavelle.UI.Localization.AppText.Get("ui.native.this.app.installation.is.missing.permission.to.use.secure.storage.update.the.app"),
                SecStatusCode.InteractionNotAllowed => Aquavelle.UI.Localization.AppText.Get("ui.native.the.device.could.not.access.its.saved.key.while.locked.unlock.the.device"),
                _ => Aquavelle.UI.Localization.AppText.Format("ui.native.the.device.could.not.access.its.saved.key.0.try.again.or.contact", status)
            });
    }
}
