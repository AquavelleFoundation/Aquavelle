// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;
namespace Aquavelle.Presentation.Preferences;

// Native trimming must not need reflection to discover a settings record's constructor/properties.
[JsonSerializable(typeof(PresentationPreferences))]
internal partial class PresentationJsonContext : JsonSerializerContext
{
}
