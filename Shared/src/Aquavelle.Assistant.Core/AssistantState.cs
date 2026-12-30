// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Assistant.Core;

public enum AssistantState
{
    Idle,
    Working,
    Navigating,
    Succeeded,
    Failed,
    Cancelled,
    Unavailable,
    Disposed,
}
