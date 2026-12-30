// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;
using Aquavelle.Application.DTOs;

namespace Aquavelle.Infrastructure.Recovery;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(WorkspaceArchive))]
[JsonSerializable(typeof(PqcWorkspaceBackupBundle))]
[JsonSerializable(typeof(ProfileRecoveryFenceSnapshot))]
internal partial class WorkspaceArchiveJsonContext : JsonSerializerContext;
