// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.Interfaces;

public interface IDatabaseInitializationService
{
    Task InitializeAsync(CancellationToken ct = default);
}
