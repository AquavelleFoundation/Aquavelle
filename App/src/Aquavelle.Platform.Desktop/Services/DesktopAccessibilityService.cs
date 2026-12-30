// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Interfaces.Platform;

namespace Aquavelle.Platform.Desktop.Services;

public sealed class DesktopAccessibilityService : IAccessibilityService
{
    // Avalonia applies desktop display scaling; no extra native text multiplier is available here.
    public double FontScale => 1.0;
    public event EventHandler? FontScaleChanged { add { } remove { } }
}
