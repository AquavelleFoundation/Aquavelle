// SPDX-License-Identifier: MPL-2.0
using SharedControl = Innvt.Framework.Avalonia.Controls.ResourceTextBlock;

namespace Aquavelle.Presentation.Controls;

/// <summary>Product text namespace over the one shared resource/value formatter.</summary>
public sealed class ResourceTextBlock : SharedControl
{
    public ResourceTextBlock() => BooleanResourcePrefix = "Text.shared.boolean.";
}
