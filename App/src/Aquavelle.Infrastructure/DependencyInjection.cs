// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Services;
using Aquavelle.Infrastructure.Recovery;
using Innvt.Framework.Contracts.Crypto;
using Microsoft.Extensions.DependencyInjection;

namespace Aquavelle.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string dbPath, bool useEncryption = false,
        Action<string>? prepareDirectory = null, Action? initializeNativeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        services.AddInnvtPqcCrypto();
        services.AddSingleton(provider => new LocalDatabaseFactory(
            dbPath, useEncryption,
            useEncryption ? new EncryptionKeyProvider(provider.GetRequiredService<ISecureStorageService>()) : null,
            prepareDirectory, initializeNativeProvider));
        services.AddSingleton<IAppInfoService>(_ => new AppInfoService(dbPath));
        services.AddSingleton<IDatabaseInitializationService, DatabaseInitializationService>();
        services.AddSingleton<ILocalProfileService, LocalProfileService>();
        services.AddSingleton<ICloudAuthorizationService, Aquavelle.Infrastructure.Identity.CloudAuthorizationService>();
        services.AddSingleton<ILocalWorkspaceService, LocalWorkspaceService>();
        services.AddSingleton<IProjectSnapshotLocalImporter, ProjectSnapshotLocalImporter>();
        services.AddSingleton<WorkspaceArchiveService>(provider =>
            new WorkspaceArchiveService(
                provider.GetRequiredService<LocalDatabaseFactory>(),
                provider.GetRequiredService<IPqcCryptoProvider>()));
        services.AddSingleton<IWorkspaceArchiveService>(provider => provider.GetRequiredService<WorkspaceArchiveService>());
        services.AddSingleton<IPqcWorkspaceArchiveService>(provider => provider.GetRequiredService<WorkspaceArchiveService>());
        services.AddSingleton<IBackupSnapshotVaultService>(provider => new SqliteBackupSnapshotVaultService(
            provider.GetRequiredService<LocalDatabaseFactory>(),
            provider.GetService<ISecureStorageService>()));

        return services;
    }
}
