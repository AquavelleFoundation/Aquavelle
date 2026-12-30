// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Assistant.Core;

public enum AssistantResultStatus
{
    Succeeded,
    Failed,
    Cancelled,
    Unavailable,
    Busy,
}

/// <summary>Explicit metadata mapping preserves the public Aquavelle enum values.</summary>
internal static class FrameworkValues
{
    public static AssistantResultStatus Map(Innvt.Framework.Core.Capabilities.AssistantResultStatus status) => status switch
    {
        Innvt.Framework.Core.Capabilities.AssistantResultStatus.Succeeded => AssistantResultStatus.Succeeded,
        Innvt.Framework.Core.Capabilities.AssistantResultStatus.Failed => AssistantResultStatus.Failed,
        Innvt.Framework.Core.Capabilities.AssistantResultStatus.Cancelled => AssistantResultStatus.Cancelled,
        Innvt.Framework.Core.Capabilities.AssistantResultStatus.Unavailable => AssistantResultStatus.Unavailable,
        Innvt.Framework.Core.Capabilities.AssistantResultStatus.Busy => AssistantResultStatus.Busy,
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    public static AssistantState Map(Innvt.Framework.Core.Capabilities.AssistantState state) => state switch
    {
        Innvt.Framework.Core.Capabilities.AssistantState.Idle => AssistantState.Idle,
        Innvt.Framework.Core.Capabilities.AssistantState.Working => AssistantState.Working,
        Innvt.Framework.Core.Capabilities.AssistantState.Navigating => AssistantState.Navigating,
        Innvt.Framework.Core.Capabilities.AssistantState.Succeeded => AssistantState.Succeeded,
        Innvt.Framework.Core.Capabilities.AssistantState.Failed => AssistantState.Failed,
        Innvt.Framework.Core.Capabilities.AssistantState.Cancelled => AssistantState.Cancelled,
        Innvt.Framework.Core.Capabilities.AssistantState.Unavailable => AssistantState.Unavailable,
        Innvt.Framework.Core.Capabilities.AssistantState.Disposed => AssistantState.Disposed,
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };
}
