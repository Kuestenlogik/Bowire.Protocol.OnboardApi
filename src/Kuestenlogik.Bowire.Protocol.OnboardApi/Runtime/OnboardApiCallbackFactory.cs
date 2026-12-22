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
    private static int s_emitted;

    /// <summary>An instance of the subclass of <paramref name="callbackBase"/> that reports to <paramref name="onMessage"/>.</summary>
    public static object Create(Type callbackBase, Action<string, object?[]> onMessage)
    {
        ArgumentNullException.ThrowIfNull(callbackBase);
        ArgumentNullException.ThrowIfNull(onMessage);
        // Not GetOrAdd(key, factory): its factory can run twice for one key,
        // and the module refuses a second type of the same name.
        if (!s_types.TryGetValue(callbackBase, out var type))
        {
            lock (s_module)
            {
                if (!s_types.TryGetValue(callbackBase, out type))
                {
                    type = Emit(callbackBase);
                    s_types[callbackBase] = type;
                }
            }
        }
        var instance = Activator.CreateInstance(type)!;
        type.GetField(SinkField)!.SetValue(instance, onMessage);
        return instance;
    }

    /// <summary>
    /// #10: a callback class the factory cannot subclass faithfully is refused by name, rather
    /// than emitted wrong or left to fail as a type load: a message with a <c>ref</c>, <c>out</c>
    /// or pointer parameter (the sink only sees copies), two messages of one name (they would
    /// collapse to one catalogue entry), or a public abstract member that is no message (nothing
    /// could implement it). Only the public API is read, as everywhere in the plugin.
    /// </summary>
    internal static void EnsureSupported(Type callbackBase)
    {
        ArgumentNullException.ThrowIfNull(callbackBase);
        var messages = OnboardApiCatalogue.CallbackMethods(callbackBase).ToList();
        foreach (var method in messages)
        {
            if (method.GetParameters().FirstOrDefault(p => p.ParameterType.IsByRef || p.ParameterType.IsPointer) is { } parameter)
            {
                throw new NotSupportedException(
                    $"{callbackBase.Name}.{method.Name} takes '{parameter.Name}' by reference or as a pointer, which Bowire cannot receive.");
            }
        }
        if (messages.GroupBy(m => m.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } overloads)
        {
            throw new NotSupportedException(
                $"{callbackBase.Name} declares {overloads.Count()} overloads of {overloads.Key}, which Bowire cannot tell apart.");
        }
        var abstractOther = callbackBase.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m => m.IsAbstract && !messages.Contains(m));
        if (abstractOther is not null)
        {
            throw new NotSupportedException(
                $"{callbackBase.Name}.{abstractOther.Name} is abstract but no message, so Bowire cannot implement it.");
        }
    }

    // Called under the module lock.
    private static Type Emit(Type callbackBase)
    {
        EnsureSupported(callbackBase);
        // Numbered: two loaded copies of a runtime have callback classes of the same name.
        var builder = s_module.DefineType(
            $"Bowire.{callbackBase.Name}Callbacks{++s_emitted}",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class,
            callbackBase);
        // The base class's own parameterless constructor, called by the
        // emitted default constructor.
        builder.DefineDefaultConstructor(MethodAttributes.Public);
        var sink = builder.DefineField(SinkField, typeof(Action<string, object?[]>), FieldAttributes.Public);
        var invoke = typeof(Action<string, object?[]>).GetMethod(nameof(Action.Invoke))!;

        // Only the messages: a virtual Dispose or anything else on the
        // class keeps the runtime's own implementation.
        foreach (var method in OnboardApiCatalogue.CallbackMethods(callbackBase))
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
