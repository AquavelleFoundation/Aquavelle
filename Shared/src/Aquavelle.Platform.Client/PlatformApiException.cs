// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Aquavelle.Platform.Contracts;

namespace Aquavelle.Platform.Client;

public sealed class PlatformApiException(HttpStatusCode statusCode, PlatformProblem problem)
    : Exception(problem.Detail ?? problem.Title)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public PlatformProblem Problem { get; } = problem;
}
