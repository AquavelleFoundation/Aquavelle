// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;

namespace Aquavelle.Application.Interfaces;

public interface IWorkspaceArchiveService
{
    Task ExportAsync(Stream destination, string password, CancellationToken ct = default);
    Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default);
    Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default);
}
