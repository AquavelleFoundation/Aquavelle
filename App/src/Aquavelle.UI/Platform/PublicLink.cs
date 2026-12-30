// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.UI.Platform;

/// <summary>Explicit external evidence navigation, without API tokens, cookies or application authority.</summary>
public static class PublicLink
{
    public static Task OpenAsync(string value, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length != 0)
            throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.choose.a.valid.https.source.or.transcript.link"));
        return NativeHost.InvokeAsync(async () =>
        {
            var launcher = NativeHost.TopLevel?.Launcher ?? throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.no.browser.launcher.is.available"));
            if (!await launcher.LaunchUriAsync(uri)) throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.this.device.could.not.open.that.link"));
        }, ct);
    }
}
