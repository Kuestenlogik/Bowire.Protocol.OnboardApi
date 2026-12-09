// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>
/// Callbacks for the runtime's <c>create</c>: a subclass of the documented
/// callback class (<c>M_{If}_IClient</c> / <c>M_{If}_IService</c>) that
/// overrides each public virtual message method and hands the message's name
/// and arguments to a sink — the documented way to receive messages, written
/// once per callback class instead of by hand per interface.
/// </summary>
internal static class OnboardApiCallbackFactory
{
    private const string SinkField = "Sink";
    private static readonly ConcurrentDictionary<Type, Type> s_types = new();
    private static readonly ModuleBuilder s_module = AssemblyBuilder
        .DefineDynamicAssembly(new AssemblyName("Kuestenlogik.Bowire.Protocol.OnboardApi.Callbacks"), AssemblyBuilderAccess.Run)
        .DefineDynamicModule("Callbacks");

    /// <summary>An instance of the subclass of <paramref name="callbackBase"/> that reports to <paramref name="onMessage"/>.</summary>
    public static object Create(Type callbackBase, Action<string, object?[]> onMessage)
    {
        ArgumentNullException.ThrowIfNull(callbackBase);
        ArgumentNullException.ThrowIfNull(onMessage);
        var type = s_types.GetOrAdd(callbackBase, Emit);
        var instance = Activator.CreateInstance(type)!;
        type.GetField(SinkField)!.SetValue(instance, onMessage);
        return instance;
    }

    private static Type Emit(Type callbackBase)
    {
        lock (s_module)
        {
            var builder = s_module.DefineType(
                "Bowire." + callbackBase.Name + "Callbacks",
                TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class,
                callbackBase);
            // The base class's own parameterless constructor, called by the
            // emitted default constructor.
            builder.DefineDefaultConstructor(MethodAttributes.Public);
            var sink = builder.DefineField(SinkField, typeof(Action<string, object?[]>), FieldAttributes.Public);
            var invoke = typeof(Action<string, object?[]>).GetMethod(nameof(Action.Invoke))!;

            foreach (var method in callbackBase.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.IsVirtual && !m.IsFinal && !m.IsSpecialName && m.ReturnType == typeof(void)
                    && m.DeclaringType != typeof(object)))
            {
                var parameters = method.GetParameters();
                var overriding = builder.DefineMethod(method.Name,
                    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig,
                    typeof(void), [.. parameters.Select(p => p.ParameterType)]);
                var il = overriding.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, sink);
                il.Emit(OpCodes.Ldstr, method.Name);
                il.Emit(OpCodes.Ldc_I4, parameters.Length);
                il.Emit(OpCodes.Newarr, typeof(object));
                for (var i = 0; i < parameters.Length; i++)
                {
                    il.Emit(OpCodes.Dup);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldarg, i + 1);
                    if (parameters[i].ParameterType.IsValueType) il.Emit(OpCodes.Box, parameters[i].ParameterType);
                    il.Emit(OpCodes.Stelem_Ref);
                }
                il.Emit(OpCodes.Callvirt, invoke);
                il.Emit(OpCodes.Ret);
                builder.DefineMethodOverride(overriding, method);
            }
            return builder.CreateType();
        }
    }
}
