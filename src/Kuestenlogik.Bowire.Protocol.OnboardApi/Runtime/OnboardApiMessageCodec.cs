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
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            root = doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"The {message.Name} message is not valid JSON: {ex.Message}", nameof(json), ex);
        }
        if (root.ValueKind != JsonValueKind.Object)
            throw new ArgumentException($"The {message.Name} message must be a JSON object with one property per parameter.", nameof(json));

        var known = message.Parameters.Select(p => p.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!known.Contains(property.Name))
            {
                throw new ArgumentException(
                    $"{message.Name} has no parameter '{property.Name}'; it takes {string.Join(", ", known)}.", nameof(json));
            }
        }

        var args = new object?[message.Parameters.Count];
        for (var i = 0; i < args.Length; i++)
        {
            var parameter = message.Parameters[i];
            var name = parameter.Name ?? $"arg{i}";
            var type = parameter.ParameterType;
            if (!root.TryGetProperty(name, out var value))
            {
                args[i] = DefaultFor(type);
                continue;
            }
            try
            {
                args[i] = value.Deserialize(type, s_options);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"{name}{FieldPath(ex.Path)}: {ex.Message}", nameof(json), ex);
            }
        }
        return args;
    }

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
