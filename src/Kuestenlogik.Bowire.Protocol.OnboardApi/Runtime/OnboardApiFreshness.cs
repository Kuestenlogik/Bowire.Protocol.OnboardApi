// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>
/// #19: a stream that starts with a current sample. A target may hand a new subscriber the
/// last sample it has, however old (the twin sends its start position first); the control
/// panel would then show that old value and derive a rate from it. Until the first sample
/// taken at or after the subscription (less the tolerance), older ones are left out; from
/// then on every frame passes. A frame whose time cannot be read passes too.
/// </summary>
internal sealed class OnboardApiFreshness(OnboardApiFreshStream setting, DateTimeOffset subscribedAt)
{
    private readonly DateTimeOffset _since = subscribedAt - TimeSpan.FromMilliseconds(setting.ToleranceMs);
    private bool _current;

    /// <summary>Whether <paramref name="frame"/> goes to the subscriber.</summary>
    public bool Passes(string frame)
    {
        if (_current) return true;
        if (Taken(frame, setting.TimestampPath) is { } taken && taken < _since) return false;
        _current = true;
        return true;
    }

    /// <summary>When the message in <paramref name="frame"/> was taken, from <paramref name="path"/>; null when unreadable.</summary>
    internal static DateTimeOffset? Taken(string frame, string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(frame);
            return At(doc.RootElement, path) is { } value ? Time(value) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? At(JsonElement root, string path)
    {
        var current = root;
        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = part;
            var index = -1;
            var bracket = part.IndexOf('[', StringComparison.Ordinal);
            if (bracket >= 0)
            {
                if (!part.EndsWith(']') || !int.TryParse(part.AsSpan(bracket + 1, part.Length - bracket - 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out index))
                    return null;
                name = part[..bracket];
            }
            if (name.Length > 0)
            {
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out current)) return null;
            }
            if (index >= 0)
            {
                if (current.ValueKind != JsonValueKind.Array || index >= current.GetArrayLength()) return null;
                current = current[index];
            }
        }
        return current;
    }

    /// <summary>Seconds and nanoseconds (the numbers of an object or list, in order), seconds, or ISO 8601 text.</summary>
    private static DateTimeOffset? Time(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            return DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var text)
                ? text : null;
        }
        var numbers = new List<double>();
        Collect(value, numbers);
        if (numbers.Count == 0 || !double.IsFinite(numbers[0])) return null;
        var seconds = numbers[0] + (numbers.Count > 1 && double.IsFinite(numbers[1]) ? numbers[1] / 1e9 : 0);
        return DateTimeOffset.UnixEpoch + TimeSpan.FromSeconds(seconds);
    }

    private static void Collect(JsonElement value, List<double> numbers)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number when value.TryGetDouble(out var number): numbers.Add(number); break;
            case JsonValueKind.Object: foreach (var p in value.EnumerateObject()) Collect(p.Value, numbers); break;
            case JsonValueKind.Array: foreach (var item in value.EnumerateArray()) Collect(item, numbers); break;
        }
    }
}
