// SPDX-License-Identifier: MPL-2.0
using System.Text;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;

namespace Aquavelle.UI.Features.Connected;

/// <summary>Client-side pre-transport validation for native report submissions.</summary>
internal static class ReportSubmissionRules
{
    public static readonly string[] Reasons =
        ["safety", "rights", "spam", "harassment", "misinformation", "other"];

    public static ReportRequest Validate(string? reason, string? details)
    {
        if (reason is null || !Reasons.Contains(reason, StringComparer.Ordinal))
            throw new ArgumentException(AppText.Get("ui.report.reason.required"));
        if (details is null || !UnicodeLimits.Fits(details, 2100, 8400))
            throw new ArgumentException(AppText.Get("ui.report.details.required"));
        var normalized = details.Trim().Normalize(NormalizationForm.FormC);
        if (normalized.Length == 0 || normalized.Contains('\0') || !UnicodeLimits.Fits(normalized, 2000, 8000))
            throw new ArgumentException(AppText.Get("ui.report.details.required"));
        return new ReportRequest(reason, details);
    }
}
