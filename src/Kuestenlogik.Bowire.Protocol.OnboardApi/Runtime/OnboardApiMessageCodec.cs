// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>
/// A form's JSON as a message's typed parameters, and a received message's
/// parameters as JSON: one property per parameter, named as the runtime
/// names it (<c>{ "Axis": { "KeyAxisIndex": 0, "Value": 0.5 } }</c>).
/// </summary>
internal static class OnboardApiMessageCodec
{
    private static readonly JsonSerializerOptions s_options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        // Telemetry reports "unknown" as NaN; a frame with it must still arrive.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        // The form sends an enum by name; numbers are read too.
        // The runtime's message lists are no collections System.Text.Json can fill.
        Converters = { new JsonStringEnumConverter(), new OnboardApiListConverter() },
    };

    /// <summary>
    /// The parameters of <paramref name="message"/> from <paramref name="json"/>.
    /// Throws an <see cref="ArgumentException"/> naming the parameter or field
    /// that does not fit.
    /// </summary>
    public static object?[] ToArguments(OnboardApiMessage message, string json)
    {
        ArgumentNullException.ThrowIfNull(message);
        JsonObject root;
        try
        {
            root = JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject
                ?? throw new ArgumentException($"The {message.Name} message must be a JSON object with one property per parameter.", nameof(json));
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"The {message.Name} message is not valid JSON: {ex.Message}", nameof(json), ex);
        }

        var parameters = message.Parameters.Select((p, i) => (Name: p.Name ?? $"arg{i}", Type: p.ParameterType)).ToList();
        Respell(root, parameters.Select(p => p.Name).ToList());
        var known = parameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var (property, _) in root)
        {
            if (!known.Contains(property))
            {
                throw new ArgumentException(
                    $"{message.Name} has no parameter '{property}'; it takes {string.Join(", ", known)}.", nameof(json));
            }
        }

        var args = new object?[parameters.Count];
        for (var i = 0; i < args.Length; i++)
        {
            var (name, type) = parameters[i];
            if (!root.TryGetPropertyValue(name, out var value))
            {
                args[i] = DefaultFor(type);
                continue;
            }
            // #10: an explicit null is no value; the runtime would get null where it expects one.
            if (value is null)
                throw new ArgumentException($"{name}: null is not a value; leave the parameter out to send its default.", nameof(json));
            Respell(value, type);
            try
            {
                args[i] = value.Deserialize(type, s_options);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"{name}{FieldPath(ex.Path)}: {ex.Message}", nameof(json), ex);
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or FormatException or OverflowException
                or ArgumentException or System.Reflection.TargetInvocationException)
            {
                // #10: whatever a runtime type or its property setter throws while it is filled is bad input
                // for this parameter, so a channel answers sendRejected and keeps going.
                var reason = ex is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner.Message : ex.Message;
                throw new ArgumentException($"{name}: {reason}", nameof(json), ex);
            }
        }
        return args;
    }

    /// <summary>
    /// #10: the workbench form camel-cases a name with underscores (<c>Key_axis</c> becomes
    /// <c>KeyAxis</c>). A property that is no name of <paramref name="type"/> but is such a
    /// spelling of one is renamed back, at every depth, so the strict codec takes it.
    /// </summary>
    private static void Respell(JsonNode node, Type type)
    {
        if (node is JsonArray array)
        {
            if (OnboardApiListConverter.ElementType(type) is { } element)
            {
                foreach (var item in array)
                {
                    if (item is not null) Respell(item, element);
                }
            }
            return;
        }
        if (node is not JsonObject obj) return;
        var properties = type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .ToList();
        Respell(obj, properties.Select(p => p.Name).ToList());
        foreach (var property in properties)
        {
            if (obj[property.Name] is { } child) Respell(child, property.PropertyType);
        }
    }

    private static void Respell(JsonObject obj, IReadOnlyList<string> names)
    {
        foreach (var name in names)
        {
            if (obj.ContainsKey(name) || !name.Contains('_', StringComparison.Ordinal)) continue;
            var spelled = CamelCased(name);
            if (spelled == name || !obj.ContainsKey(spelled)) continue;
            var value = obj[spelled];
            obj.Remove(spelled);
            obj[name] = value;
        }
    }

    /// <summary>The workbench form's spelling: an underscore before a lower-case letter is dropped and the letter raised.</summary>
    internal static string CamelCased(string name)
        => System.Text.RegularExpressions.Regex.Replace(name, "_([a-z])", m => m.Groups[1].Value.ToUpperInvariant());

    /// <summary>The parameters of a received <paramref name="message"/> as one JSON object.</summary>
    public static string ToJson(OnboardApiMessage message, object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(arguments);
        var obj = new JsonObject();
        for (var i = 0; i < message.Parameters.Count && i < arguments.Length; i++)
        {
            var parameter = message.Parameters[i];
            obj[parameter.Name ?? $"arg{i}"] = JsonSerializer.SerializeToNode(arguments[i], parameter.ParameterType, s_options);
        }
        return obj.ToJsonString();
    }

    /// <summary>
    /// What a parameter the form left out stands for: the form omits an
    /// enum's first value and an empty string, so those are what it means.
    /// </summary>
    private static object? DefaultFor(Type type)
    {
        if (type == typeof(string)) return "";
        if (type.IsEnum)
        {
            var values = Enum.GetValues(type);
            return values.Length > 0 ? values.GetValue(0) : Activator.CreateInstance(type);
        }
        if (type.IsValueType) return Activator.CreateInstance(type);
        return type.GetConstructor(Type.EmptyTypes) is not null ? Activator.CreateInstance(type) : null;
    }

    /// <summary><c>$.Value</c> → <c>.Value</c>, <c>$</c> → empty.</summary>
    private static string FieldPath(string? jsonPath)
        => string.IsNullOrEmpty(jsonPath) || jsonPath == "$" ? "" : jsonPath.StartsWith('$') ? jsonPath[1..] : "." + jsonPath;
}
