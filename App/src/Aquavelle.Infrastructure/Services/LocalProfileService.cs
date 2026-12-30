// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Domain.Entities;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Services;

public sealed class LocalProfileService(LocalDatabaseFactory factory) : ILocalProfileService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => ReadOrSaveAsync(null, Currency.INR, ct);

    public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default)
    {
        // Enforce invariants before opening a database or changing any stored value.
        AppProfile.ValidatePreferences(displayName, preferredCurrency);
        return ReadOrSaveAsync(displayName, preferredCurrency, ct);
    }

    private async Task<AppProfileDto> ReadOrSaveAsync(string? displayName, Currency preferredCurrency, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
            var profile = await db.AppProfiles.OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (profile is null)
            {
                profile = AppProfile.Create();
                db.AppProfiles.Add(profile);
            }

            if (displayName is not null)
                profile.UpdatePreferences(displayName, preferredCurrency);

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new AppProfileDto(profile.Id, profile.DisplayName, profile.PreferredCurrency, profile.CreatedAtUtc);
        }
        finally
        {
            _gate.Release();
        }
    }
}
