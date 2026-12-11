// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Kuestenlogik.Bowire.Control;
using Microsoft.Extensions.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;

/// <summary>
/// Reads the control panel presets from <c>Bowire:Plugins:OnboardApi:ControlPresets</c>:
/// each preset's elements, the bindings that send from them, the feeds that show
/// what the target reports, and the controller mappings. Nothing has a default in
/// code. A setting that cannot be read leaves its entry out and is named in the
/// problems, with its full key.
/// </summary>
internal static class OnboardApiControlPresets
{
    /// <summary>The presets under <paramref name="section"/> (the plugin's section).</summary>
    /// <param name="section">The plugin's configuration section.</param>
    /// <param name="problems">Where settings that cannot be used are named.</param>
    /// <param name="offers">Whether a configured connection offers a service's method; null when no runtime is loaded to tell.</param>
    public static IReadOnlyList<BowireControlPreset> Bind(IConfiguration section, List<string> problems, Func<string, string, bool>? offers)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(problems);
        var presets = new List<BowireControlPreset>();
        foreach (var p in section.GetSection("ControlPresets").GetChildren())
        {
            var id = p["Id"] ?? "";
            if (id.Length == 0)
            {
                problems.Add($"A control preset is left out: {p.Path}:Id is missing.");
                continue;
            }
            var elements = Each(p.GetSection("Elements"), problems, Element);
            presets.Add(new BowireControlPreset(
                id,
                p["DisplayName"] ?? id,
                Each(p.GetSection("Bindings"), problems, (b, list) => Offered(Binding(b, list), b, list, offers, x => (x.Service, x.Method))),
                elements,
                Each(p.GetSection("Feeds"), problems, (f, list) => Offered(Feed(f, elements, list), f, list, offers, x => (x.Service, x.Method))),
                Each(p.GetSection("Gamepad"), problems, Mapping)));
        }
        return presets;
    }

    private static List<T> Each<T>(IConfigurationSection list, List<string> problems, Func<IConfigurationSection, List<string>, T?> read)
        where T : class
    {
        var items = new List<T>();
        foreach (var entry in list.GetChildren())
        {
            if (read(entry, problems) is { } item) items.Add(item);
        }
        return items;
    }

    private static T? Offered<T>(T? item, IConfigurationSection entry, List<string> problems, Func<string, string, bool>? offers,
        Func<T, (string Service, string Method)> call)
        where T : class
    {
        if (item is null || offers is null) return item;
        var (service, method) = call(item);
        if (offers(service, method)) return item;
        problems.Add($"A control preset entry is left out: {entry.Path} names {service}/{method}, which no configured connection offers.");
        return null;
    }

    private static BowireControlElement? Element(IConfigurationSection e, List<string> problems)
    {
        if (!Text(e, "Id", problems, out var id) || !Text(e, "Kind", problems, out var kind)) return null;
        // A kind of the panel's own, or an extension's: those carry a dot
        // (kuestenlogik.attitude). Which extensions a host loads is the host's to
        // say; it shows an element whose extension is missing as such.
        if (!BowireControlElementKinds.All.Contains(kind, StringComparer.Ordinal) && !IsExtensionKind(kind))
        {
            problems.Add($"A control preset entry is left out: {e.Path}:Kind is '{kind}', which is neither one of "
                + $"{string.Join(", ", BowireControlElementKinds.All)} nor an extension's kind (a name with a dot).");
            return null;
        }
        return new BowireControlElement(id, kind, e["Label"] ?? id, e["Orientation"], Flag(e["Centered"]), Flag(e["Springs"]));
    }

    private static BowireControlBinding? Binding(IConfigurationSection b, List<string> problems)
    {
        if (!Text(b, "Id", problems, out var id) || !Text(b, "Input", problems, out var input)
            || !Text(b, "Service", problems, out var service) || !Text(b, "Method", problems, out var method)
            || !Text(b, "Template", problems, out var template) || !Text(b, "ValuePath", problems, out var valuePath)
            || !Number(b, "Min", problems, out var min) || !Number(b, "Max", problems, out var max)
            || !Number(b, "Neutral", problems, out var neutral))
        {
            return null;
        }
        return new BowireControlBinding(id, input, service, method, template, valuePath, min, max, neutral,
            Flag(b["DeadMan"]), string.IsNullOrEmpty(b["TargetKeyPath"]) ? null : b["TargetKeyPath"]);
    }

    private static BowireControlFeed? Feed(IConfigurationSection f, IReadOnlyList<BowireControlElement> elements, List<string> problems)
    {
        if (!Text(f, "Id", problems, out var id) || !Text(f, "Element", problems, out var element)
            || !Text(f, "Service", problems, out var service) || !Text(f, "Method", problems, out var method)
            || !Text(f, "ValuePath", problems, out var valuePath)
            || !Number(f, "Min", problems, out var min) || !Number(f, "Max", problems, out var max)
            || !Fills(f, element, elements, problems, out var value) || !Derives(f, problems, out var derive, out var longitudePath))
        {
            return null;
        }
        return new BowireControlFeed(id, element, service, method, f["Request"] ?? "{}", valuePath, min, max,
            Optional(f["Unit"]), Optional(f["Match"]))
        {
            Value = value, Derive = derive, LongitudePath = longitudePath,
        };
    }

    /// <summary>
    /// A feed to an instrument names which of its values it fills (roll, pitch); a
    /// feed to one of the panel's own displays fills its only value and names none.
    /// </summary>
    private static bool Fills(IConfigurationSection f, string element, IReadOnlyList<BowireControlElement> elements, List<string> problems, out string? value)
    {
        value = Optional(f["Value"]);
        var target = elements.FirstOrDefault(e => string.Equals(e.Id, element, StringComparison.Ordinal));
        if (target is null)
        {
            problems.Add($"A control preset entry is left out: {f.Path}:Element is '{element}', which is not an element of this preset.");
            return false;
        }
        if (IsExtensionKind(target.Kind) && value is null)
        {
            problems.Add($"A control preset entry is left out: {f.Path}:Value is missing; '{element}' is an instrument and the feed names the value it fills.");
            return false;
        }
        if (!IsExtensionKind(target.Kind) && value is not null)
        {
            problems.Add($"A control preset entry is left out: {f.Path}:Value is '{value}', but '{element}' is a {target.Kind}, which shows one value only.");
            return false;
        }
        return true;
    }

    /// <summary>A derivation the panel knows; a ground speed or course also reads a longitude.</summary>
    private static bool Derives(IConfigurationSection f, List<string> problems, out string? derive, out string? longitudePath)
    {
        derive = Optional(f["Derive"]);
        longitudePath = Optional(f["LongitudePath"]);
        if (derive is not null && !BowireControlFeedDerivations.All.Contains(derive, StringComparer.Ordinal))
        {
            problems.Add($"A control preset entry is left out: {f.Path}:Derive is '{derive}'; it is one of {string.Join(", ", BowireControlFeedDerivations.All)}.");
            return false;
        }
        if (BowireControlFeedDerivations.ReadsAPosition(derive) && longitudePath is null)
        {
            problems.Add($"A control preset entry is left out: {f.Path}:LongitudePath is missing; a {derive} reads the latitude at ValuePath and the longitude there.");
            return false;
        }
        if (!BowireControlFeedDerivations.ReadsAPosition(derive) && longitudePath is not null)
        {
            problems.Add($"A control preset entry is left out: {f.Path}:LongitudePath is set, but only a ground speed or course reads a longitude.");
            return false;
        }
        return true;
    }

    private static bool IsExtensionKind(string kind) => kind.Contains('.', StringComparison.Ordinal);

    private static string? Optional(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static BowireControlGamepadMapping? Mapping(IConfigurationSection g, List<string> problems)
    {
        if (!Text(g, "Input", problems, out var input) || !Text(g, "Source", problems, out var source)) return null;
        if (!int.TryParse(g["Index"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
        {
            problems.Add($"A controller mapping is left out: {g.Path}:Index must be a whole number, not '{g["Index"]}'.");
            return null;
        }
        var step = 0;
        if (g["Step"] is { Length: > 0 } s && !int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out step))
        {
            problems.Add($"A controller mapping is left out: {g.Path}:Step must be a whole number, not '{s}'.");
            return null;
        }
        return new BowireControlGamepadMapping(input, source, index, Flag(g["Invert"]), step);
    }

    private static bool Text(IConfigurationSection s, string key, List<string> problems, out string value)
    {
        value = s[key] ?? "";
        if (value.Length > 0) return true;
        problems.Add($"A control preset entry is left out: {s.Path}:{key} is missing.");
        return false;
    }

    private static bool Number(IConfigurationSection s, string key, List<string> problems, out double value)
    {
        if (double.TryParse(s[key], NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value)) return true;
        problems.Add($"A control preset entry is left out: {s.Path}:{key} must be a number, not '{s[key]}'.");
        return false;
    }

    private static bool Flag(string? value) => bool.TryParse(value, out var on) && on;
}
