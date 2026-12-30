// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Domain.Enums;

namespace Aquavelle.Application.Interfaces;

public interface ILocalProfileService
{
    Task<AppProfileDto> GetAsync(CancellationToken ct = default);
    Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default);
}
