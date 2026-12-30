// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.Interfaces.Platform;

public interface IAccessibilityService
{
    double FontScale { get; }
    event EventHandler? FontScaleChanged;
}
