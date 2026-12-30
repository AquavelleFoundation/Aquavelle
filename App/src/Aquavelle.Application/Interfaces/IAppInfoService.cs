// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;

namespace Aquavelle.Application.Interfaces;

public interface IAppInfoService
{
    AppStatusDto GetStatus();
}
