// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Presentation.Validation;

public static class ValidationSetup
{
    /// <summary>Host commands already own validation; avoid a second Avalonia data-annotations validator.</summary>
    public static void UseCommandValidation()
    {
        // Avalonia 12 disables its data-annotations plugin by default and no longer exposes
        // configurable binding plugins. Keep the host entry point without changing command validation.
    }
}
