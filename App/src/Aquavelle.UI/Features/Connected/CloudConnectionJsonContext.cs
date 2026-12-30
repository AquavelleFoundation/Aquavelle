// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;
using Aquavelle.Application.DTOs;
namespace Aquavelle.UI.Features.Connected;
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CloudConnectionOptions))]
internal partial class CloudConnectionJsonContext : JsonSerializerContext;
