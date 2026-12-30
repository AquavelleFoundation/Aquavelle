// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Client;

/// <summary>Creates an origin-bound transport without redirects or ambient cookie credentials.</summary>
public static class PlatformTransport
{
    /// <summary>The caller owns and disposes the returned client.</summary>
    public static HttpClient Create(Uri gateway, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        if (!gateway.IsAbsoluteUri || gateway.Scheme is not ("https" or "http") ||
            !string.IsNullOrEmpty(gateway.UserInfo) || !string.IsNullOrEmpty(gateway.Query) ||
            !string.IsNullOrEmpty(gateway.Fragment) || !gateway.AbsolutePath.EndsWith('/'))
            throw new ArgumentException("Configure an absolute HTTP(S) gateway ending in / without credentials, query or fragment.", nameof(gateway));
        return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = !gateway.IsLoopback })
        {
            BaseAddress = gateway,
            Timeout = timeout ?? TimeSpan.FromMinutes(5)
        };
    }
}
