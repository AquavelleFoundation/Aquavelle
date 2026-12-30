// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Aquavelle.UI.Tests.Features.Workspace;

internal class StorageTestProxy : DispatchProxy
{
    private object _target = null!;

    internal static TInterface Wrap<TInterface>(object target) where TInterface : class
    {
        var proxy = Create<TInterface, StorageTestProxy>();
        ((StorageTestProxy)(object)proxy)._target = target;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        var parameterTypes = Array.ConvertAll(targetMethod.GetParameters(), p => p.ParameterType);
        var method = _target.GetType().GetMethod(
            targetMethod.Name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            types: parameterTypes,
            modifiers: null)
            ?? throw new NotSupportedException($"Test double {_target.GetType().Name} does not implement {targetMethod.Name}.");
        try
        {
            return method.Invoke(_target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
