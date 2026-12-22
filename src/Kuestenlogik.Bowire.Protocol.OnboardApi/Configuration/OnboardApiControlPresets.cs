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
            var elements = Each(p.GetSection("Elements"), problems, (e, list) => Element(e, list, offers));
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

    private static BowireControlElement? Element(IConfigurationSection e, List<string> problems, Func<string, string, bool>? offers)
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
        if (!Place(e, "Row", problems, out var row) || !Place(e, "Column", problems, out var column)) return null;
        return new BowireControlElement(id, kind, e["Label"] ?? id, e["Orientation"], Flag(e["Centered"]), Flag(e["Springs"]))
        {
            Group = Optional(e["Group"]),
            Row = row,
            Column = column,
            Mission = Mission(e.GetSection("Mission"), id, problems, offers),
            Guidance = Guidance(e.GetSection("Guidance"), problems),
        };
    }

    /// <summary>
    /// #21: the element's row in its group, or its place in that row (Bowire #1203, #1204), from 1;
    /// absent is 0, which keeps list order.
    /// </summary>
    private static bool Place(IConfigurationSection e, string key, List<string> problems, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(e[key])) return true;
        if (int.TryParse(e[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0) return true;
        problems.Add($"A control preset entry is left out: {e.Path}:{key} must be a whole number from 1, not '{e[key]}'.");
        return false;
    }

    /// <summary>
    /// How the target takes the element's route as a mission and flies it itself
    /// (Bowire #1208): the store, perform and abort calls, where the waypoints go in
    /// the store request, and the status feed with the active waypoint and the
    /// target's state. None when the element has no mission; a mission that cannot
    /// be used is left out whole and named, so the map keeps its other parts.
    /// </summary>
    private static BowireControlMission? Mission(IConfigurationSection m, string element, List<string> problems, Func<string, string, bool>? offers)
    {
        if (!m.Exists()) return null;
        var store = Call(m.GetSection("Store"), problems, offers);
        var perform = Call(m.GetSection("Perform"), problems, offers);
        var abort = Call(m.GetSection("Abort"), problems, offers);
        var status = Status(m.GetSection("Status"), element, problems, offers);
        if (store is null || perform is null || abort is null || status is null
            || !Text(m, "WaypointsPath", problems, out var waypoints) || !Text(m, "WaypointTemplate", problems, out var waypoint)
            || !Text(m, "LatitudePath", problems, out var latitude) || !Text(m, "LongitudePath", problems, out var longitude)
            || !Text(m, "StatePath", problems, out var state))
        {
            problems.Add($"The mission of {m.Path} is left out; the map keeps its route without it.");
            return null;
        }
        return new BowireControlMission
        {
            Store = store,
            WaypointsPath = waypoints,
            WaypointTemplate = waypoint,
            LatitudePath = latitude,
            LongitudePath = longitude,
            AltitudePath = Optional(m["AltitudePath"]),
            Perform = perform,
            Abort = abort,
            Status = status,
            StatePath = state,
            DoneStates = Texts(m.GetSection("DoneStates")),
            StoppedStates = Texts(m.GetSection("StoppedStates")),
            ContinuesWithoutOperator = Flag(m["ContinuesWithoutOperator"]),
        };
    }

    private static BowireControlMissionCall? Call(IConfigurationSection c, List<string> problems, Func<string, string, bool>? offers)
    {
        if (!Text(c, "Service", problems, out var service) || !Text(c, "Method", problems, out var method)) return null;
        var call = new BowireControlMissionCall(service, method, c["Template"] ?? "{}");
        return Offered(call, c, problems, offers, x => (x.Service, x.Method));
    }

    /// <summary>The mission's status: a feed to the element, its value path naming the active waypoint.</summary>
    private static BowireControlFeed? Status(IConfigurationSection f, string element, List<string> problems, Func<string, string, bool>? offers)
    {
        if (!Text(f, "Service", problems, out var service) || !Text(f, "Method", problems, out var method)
            || !Text(f, "ValuePath", problems, out var valuePath))
        {
            return null;
        }
        var feed = new BowireControlFeed(f["Id"] ?? element + "-mission", element, service, method, f["Request"] ?? "{}", valuePath, 0, 0,
            null, Optional(f["Match"]));
        return Offered(feed, f, problems, offers, x => (x.Service, x.Method));
    }

    private static List<string> Texts(IConfigurationSection list)
        => list.GetChildren().Select(c => c.Value).OfType<string>().Where(v => v.Length > 0).ToList();

    /// <summary>
    /// #26: how Bowire flies the element's route on stick input (Bowire #1207), or none.
    /// A number that is no number is a configuration problem; the element stays, unflown.
    /// </summary>
    private static BowireControlGuidance? Guidance(IConfigurationSection g, List<string> problems)
    {
        if (!g.Exists()) return null;
        var numbers = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var key in GuidanceNumbers)
        {
            if (g[key] is null) continue;
            if (!Number(g, key, problems, out var value)) return null;
            numbers[key] = value;
        }
        double Of(string key) => numbers.GetValueOrDefault(key);
        return new BowireControlGuidance
        {
            Forward = Axis(g.GetSection("Forward")),
            Lateral = Axis(g.GetSection("Lateral")),
            Yaw = Axis(g.GetSection("Yaw")),
            Vertical = Axis(g.GetSection("Vertical")),
            FullSpeedMps = Of("FullSpeedMps"),
            FullYawDegPerS = Of("FullYawDegPerS"),
            FullClimbMps = Of("FullClimbMps"),
            SpeedLimitMps = Of("SpeedLimitMps"),
            ArrivalToleranceM = Of("ArrivalToleranceM"),
            SlowdownM = Of("SlowdownM"),
            YawFullAtDeg = Of("YawFullAtDeg"),
        };
    }

    private static readonly string[] GuidanceNumbers =
        ["FullSpeedMps", "FullYawDegPerS", "FullClimbMps", "SpeedLimitMps", "ArrivalToleranceM", "SlowdownM", "YawFullAtDeg"];

    private static BowireControlGuidanceAxis? Axis(IConfigurationSection a)
        => string.IsNullOrEmpty(a["Input"]) ? null : new BowireControlGuidanceAxis(a["Input"]!, Flag(a["Invert"]));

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
        var choices = Texts(b.GetSection("Choices"));
        if (choices.Count > 0 && !(Index(min) && Index(max) && Index(neutral)))
        {
            problems.Add($"A control preset entry is left out: {b.Path} has {choices.Count} choices, so Min, Max and Neutral "
                + $"are whole indices from 0 to {choices.Count - 1}, not {Show(min)}, {Show(max)} and {Show(neutral)}.");
            return null;
        }
        return new BowireControlBinding(id, input, service, method, template, valuePath, min, max, neutral,
            Flag(b["DeadMan"]), string.IsNullOrEmpty(b["TargetKeyPath"]) ? null : b["TargetKeyPath"])
        {
            Choices = choices.Count > 0 ? choices : null,
        };

        bool Index(double value) => value >= 0 && value < choices.Count && value == Math.Floor(value);
    }

    private static string Show(double value) => value.ToString(CultureInfo.InvariantCulture);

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
            // #19: derivations run over the time the target took the sample (Bowire #1200), and an older one is skipped.
            TimePath = Optional(f["TimePath"]),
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
