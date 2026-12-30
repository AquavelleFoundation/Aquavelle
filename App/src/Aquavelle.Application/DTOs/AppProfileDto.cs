// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.Enums;

namespace Aquavelle.Application.DTOs;

public sealed record AppProfileDto(Guid Id, string DisplayName, Currency PreferredCurrency, DateTime CreatedAtUtc);
