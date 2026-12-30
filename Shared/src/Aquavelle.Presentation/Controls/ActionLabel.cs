// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Presentation.Design;
using SharedControl = Innvt.Framework.Avalonia.Controls.ActionLabel;

namespace Aquavelle.Presentation.Controls;

/// <summary>Product aliases over the shared decorative icon and action label.</summary>
public sealed class ActionLabel : SharedControl
{
    public ActionLabel() => IconAliases = IconGeometry.Aliases;
}
