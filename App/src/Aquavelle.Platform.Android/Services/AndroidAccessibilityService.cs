// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Interfaces.Platform;
using Android.Content;

namespace Aquavelle.Platform.Android.Services;

public sealed class AndroidAccessibilityService(Context context) : IAccessibilityService
{
    public double FontScale => context.Resources?.Configuration?.FontScale ?? 1.0;
    public event EventHandler? FontScaleChanged;
    public void NotifyFontScaleChanged() => FontScaleChanged?.Invoke(this, EventArgs.Empty);
}
