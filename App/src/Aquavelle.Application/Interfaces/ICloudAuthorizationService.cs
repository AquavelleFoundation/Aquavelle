// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;

namespace Aquavelle.Application.Interfaces;

public interface ICloudAuthorizationService
{
    Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default);
    Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default);
    Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default);
    Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default);
}
