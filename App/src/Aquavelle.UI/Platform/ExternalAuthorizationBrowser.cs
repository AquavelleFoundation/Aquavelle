// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Aquavelle.Application.Interfaces.Platform;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Aquavelle.UI.Platform;

public sealed class ExternalAuthorizationBrowser : IAuthorizationBrowser
{
    public Func<TopLevel?>? GetTopLevel { get; set; }
    public async Task<Uri> AuthorizeAsync(Uri authorizationUri, Uri redirectUri, CancellationToken ct = default)
    {
        var topLevel = GetTopLevel?.Invoke() ?? throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.open.the.application.window.before.signing.in"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS())
        {
            if (redirectUri.Scheme != "com.innvt.aquavelle") throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.use.the.registered.mobile.callback.on.this.device"));
            var callback = AuthorizationCallbackBroker.Begin(redirectUri, timeout.Token);
            try
            {
                if (!await NativeHost.InvokeAsync(async () => await topLevel.Launcher.LaunchUriAsync(authorizationUri), timeout.Token)) throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.this.device.could.not.open.its.system.browser"));
                return await callback;
            }
            finally { AuthorizationCallbackBroker.Cancel(); }
        }
        if (!redirectUri.IsLoopback || redirectUri.Scheme != "http") throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.use.the.registered.loopback.callback.on.desktop"));
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{redirectUri.Port}/");
        listener.Start();
        if (!await NativeHost.InvokeAsync(async () => await topLevel.Launcher.LaunchUriAsync(authorizationUri), timeout.Token)) throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.the.system.browser.could.not.be.opened"));
        while (true)
        {
            var context = await listener.GetContextAsync().WaitAsync(timeout.Token);
            if (context.Request.Url is not { } callback || callback.AbsolutePath != redirectUri.AbsolutePath
                || context.Request.RemoteEndPoint is not { } remote || !IPAddress.IsLoopback(remote.Address))
            { context.Response.StatusCode = 404; context.Response.Close(); continue; }
            context.Response.ContentType = "text/plain; charset=utf-8";
            var message = System.Text.Encoding.UTF8.GetBytes(Aquavelle.UI.Localization.AppText.Get("ui.return.to.aquavelle.to.finish.signing.in.you.can.close.this.tab"));
            await context.Response.OutputStream.WriteAsync(message, timeout.Token);
            context.Response.Close(); return callback;
        }
    }
}
