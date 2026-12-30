// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;

namespace Aquavelle.Infrastructure.Services;

public sealed class AppInfoService : IAppInfoService
{
    private readonly string _dbPath;

    public AppInfoService(string dbPath)
    {
        _dbPath = dbPath;
    }

    public AppStatusDto GetStatus() => new("Aquavelle", typeof(AppInfoService).Assembly.GetName().Version?.ToString(3) ?? "unknown", _dbPath);
}
