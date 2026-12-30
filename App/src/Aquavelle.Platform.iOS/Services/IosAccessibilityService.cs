// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Interfaces.Platform;
using Foundation;
using UIKit;

namespace Aquavelle.Platform.iOS.Services;

public sealed class IosAccessibilityService : IAccessibilityService, IDisposable
{
    private readonly NSObject _observer;

    public IosAccessibilityService()
    {
        _observer = UIApplication.Notifications.ObserveContentSizeCategoryChanged((_, _) => FontScaleChanged?.Invoke(this, EventArgs.Empty));
    }

    public double FontScale
    {
        get
        {
            using var font = UIFont.GetPreferredFontForTextStyle(UIFontTextStyle.Body);
            return font is null ? 1.0 : (double)font.PointSize / 17.0;
        }
    }

    public event EventHandler? FontScaleChanged;
    public void Dispose() => _observer.Dispose();
}
