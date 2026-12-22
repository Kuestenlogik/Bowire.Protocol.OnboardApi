// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kuestenlogik.Bowire.Control;
using Microsoft.Extensions.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests;

/// <summary>
/// #23: the sample drone preset hands the map's route to the twin as a
/// MissionCtrl mission (Bowire #1208): stored, performed, followed by its
/// status to done, or aborted. The requests are built from the preset the way
/// Bowire builds them, so the preset's shapes are what is tested.
/// </summary>
[Collection(TheDrone.Name)]
public sealed class TwinMissionTests
{
    private const string Positions = "CoordinateFrame";
    private const double MetresPerDegree = 111_320.0;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BowireControlMission MissionOf(Twin twin)
        => ((IBowireControlPresets)twin.Plugin).GetControlPresets().Single(p => p.Id == "drone")
            .Elements.Single(e => e.Kind == "kuestenlogik.map").Mission
            ?? throw new InvalidOperationException("The sample's map has no mission: " + twin.Plugin.Description);

    /// <summary>The preset's mission names calls the runtime offers, and reads without a configuration problem.</summary>
    [Fact]
    public async Task Sample_DronePreset_HandsTheMapsRouteToTheTwinAsAMission()
    {
        await using var twin = await Twin.OpenAsync(needsTwin: false, flies: true);

        var mission = MissionOf(twin);

        Assert.Equal(("MissionCtrl", "ConfigStoreMission"), (mission.Store!.Service, mission.Store.Method));
        Assert.Equal(("MissionCtrl", "CmdPerformMission"), (mission.Perform!.Service, mission.Perform.Method));
        Assert.Equal(("MissionCtrl", "CmdAbortMission"), (mission.Abort!.Service, mission.Abort.Method));
        Assert.Equal(("MissionCtrl", "ReportMissionStatus"), (mission.Status!.Service, mission.Status.Method));
        Assert.Contains("Completed", mission.DoneStates!);
        Assert.Contains("Aborted", mission.StoppedStates!);
        Assert.DoesNotContain("ControlPresets", twin.Plugin.Description, StringComparison.Ordinal);
        // the runtime takes the store request the preset builds
        var endpoint = twin.Endpoint("MissionCtrl");
        Assert.NotNull(endpoint.Sendable("ConfigStoreMission"));
        Assert.NotNull(endpoint.Sendable("CmdPerformMission"));
        Assert.NotNull(endpoint.Sendable("CmdAbortMission"));
    }

    /// <summary>A three-point route flown to done; then one aborted mid-route.</summary>
    [Fact]
    public async Task Twin_FliesTheMapsRouteAsAMission_AndAbortsOne()
    {
        await using var twin = await Twin.OpenAsync(flies: true);
        var mission = MissionOf(twin);
        var deadline = TimeSpan.FromSeconds(twin.Settings.GetValue<int>("MissionDeadlineSeconds"));
        var leg = twin.Settings.GetValue<double>("MissionLegMetres");
        var (lat, lon) = await HereAsync(twin);
        var dLat = leg / MetresPerDegree;
        var dLon = leg / (MetresPerDegree * Math.Cos(lat * Math.PI / 180));
        (double, double)[] route = [(lat + dLat, lon), (lat + dLat, lon + dLon), (lat, lon + dLon)];

        await using (var status = await twin.SubscribeAsync(mission.Status!.Service, mission.Status.Method, Ct))
        {
            await StartAsync(twin, mission, route);
            var (state, active) = await UntilEndAsync(status, mission, deadline);
            Assert.True(state == "Completed", $"The route ended {state}.");
            Assert.Equal([0, 1, 2], active.Distinct().Where(i => i >= 0).Order());
        }

        await using (var status = await twin.SubscribeAsync(mission.Status!.Service, mission.Status.Method, Ct))
        {
            await StartAsync(twin, mission, [.. route.Reverse()]);
            await UntilActiveAsync(status, mission, deadline);
            await twin.SendAsync(mission.Abort!.Service, mission.Abort.Method, mission.Abort.Template, Ct);
            var (state, _) = await UntilEndAsync(status, mission, deadline);
            Assert.Contains(state.Split(' ')[0], mission.StoppedStates!);
        }
    }

    private static async Task<(double Lat, double Lon)> HereAsync(Twin twin)
    {
        await using var frames = await twin.SubscribeAsync(Positions, "ReportPositions", Ct);
        var prefix = twin.Settings["DroneKeyPrefix"] ?? "";
        while (true)
        {
            var frame = JsonNode.Parse((await frames.NextAsync(twin.Deadline)).GetRawText())!;
            if (frame["KeyId"]?.GetValue<string>() is not { } key || !key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var e = frame["PositionList"]![0]!["Ellipsoidal"]![0]!;
            return (e["Latitude"]!.GetValue<double>(), e["Longitude"]!.GetValue<double>());
        }
    }

    /// <summary>
    /// Store and perform, as Bowire does: the waypoint template filled per point, the list put at its path. The twin
    /// reports a stored mission back; the perform goes out once it has, so a store that never arrived is named.
    /// </summary>
    private static async Task StartAsync(Twin twin, BowireControlMission mission, (double Lat, double Lon)[] route)
    {
        await using var stored = await twin.SubscribeAsync(mission.Store!.Service, "ReportStoredMission", Ct);
        var store = JsonNode.Parse(mission.Store!.Template)!;
        var list = (JsonArray)At(store, mission.WaypointsPath)!;
        foreach (var (lat, lon) in route)
        {
            var point = JsonNode.Parse(mission.WaypointTemplate)!;
            Set(point, mission.LatitudePath, lat);
            Set(point, mission.LongitudePath, lon);
            list.Add(point);
        }
        await twin.SendAsync(mission.Store.Service, mission.Store.Method, store.ToJsonString(), Ct);
        await UntilStoredAsync(twin, stored, mission, route[0].Lat);
        await twin.SendAsync(mission.Perform!.Service, mission.Perform.Method, mission.Perform.Template, Ct);
    }

    /// <summary>Waits for the twin's report of the mission just stored: its first waypoint's latitude tells it from an older one.</summary>
    private static async Task UntilStoredAsync(Twin twin, Frames stored, BowireControlMission mission, double latitude)
    {
        using var cts = new CancellationTokenSource(twin.Deadline);
        var seen = new List<string>();
        while (true)
        {
            Assert.False(cts.IsCancellationRequested, $"The twin did not report the stored mission within {twin.Deadline.TotalSeconds:0} s; reports seen: {string.Join(" | ", seen)}");
            var report = JsonNode.Parse((await stored.NextAsync(twin.Deadline)).GetRawText());
            seen.Add(report?.ToJsonString() ?? "");
            var first = (At(report, mission.WaypointsPath) as JsonArray)?.FirstOrDefault();
            if (At(first, mission.LatitudePath) is { } lat && Math.Abs(lat.GetValue<double>() - latitude) < 1e-9) return;
        }
    }

    /// <summary>
    /// Follows the mission until it ends. The twin repeats its last status at an interval, so the stream opens with the
    /// end of the mission flown before under the same name: an end counts only once this mission was seen running.
    /// </summary>
    private static async Task<(string State, List<int> Active)> UntilEndAsync(Frames status, BowireControlMission mission, TimeSpan deadline)
    {
        using var cts = new CancellationTokenSource(deadline);
        var active = new List<int>();
        var states = new List<string>();
        var running = false;
        while (true)
        {
            Assert.False(cts.IsCancellationRequested, $"The mission did not end within {deadline.TotalSeconds:0} s; states seen: {string.Join(", ", states.Distinct())}.");
            var frame = await status.NextAsync(deadline);
            if (Read(frame, mission) is not var (state, index)) continue;
            states.Add(state);
            var ended = mission.DoneStates!.Contains(state) || mission.StoppedStates!.Contains(state);
            if (!ended) running = true;
            if (!running) continue;
            active.Add(index);
            if (ended) return (WithReason(frame, state), active);
        }
    }

    private static async Task UntilActiveAsync(Frames status, BowireControlMission mission, TimeSpan deadline)
    {
        using var cts = new CancellationTokenSource(deadline);
        while (true)
        {
            Assert.False(cts.IsCancellationRequested, $"The mission did not start within {deadline.TotalSeconds:0} s.");
            if (Read(await status.NextAsync(deadline), mission) is ("Executing", >= 0)) return;
        }
    }

    /// <summary>The twin's reason for an end other than done, after the state: "Aborted (taken over by the joystick)".</summary>
    private static string WithReason(JsonElement frame, string state)
        => At(JsonNode.Parse(frame.GetRawText()), ReasonPath)?.ToString() is { Length: > 0 } reason ? $"{state} ({reason})" : state;

    /// <summary>Where the twin reports why a mission ended or a command was refused.</summary>
    private const string ReasonPath = "MissionStatus.CurrentAction.CurrentTask.AdditionalInfo[Name=Reason].StrValue";

    /// <summary>A status message of this mission: its state and active waypoint.</summary>
    private static (string State, int Active)? Read(JsonElement frame, BowireControlMission mission)
    {
        var root = JsonNode.Parse(frame.GetRawText())!;
        var match = mission.Status!.Match ?? "";
        var eq = match.IndexOf('=', StringComparison.Ordinal);
        if (eq > 0 && At(root, match[..eq])?.ToString() != match[(eq + 1)..]) return null;
        if (At(root, mission.StatePath)?.ToString() is not { Length: > 0 } state) return null;
        var active = At(root, mission.Status.ValuePath) is { } n && long.TryParse(n.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? (int)i : -1;
        return (state, active);
    }

    /// <summary>A node by the panel's path syntax: names, [index] and [Field=value].</summary>
    private static JsonNode? At(JsonNode? node, string path)
    {
        foreach (var part in path.Split('.'))
        {
            var bracket = part.IndexOf('[', StringComparison.Ordinal);
            var name = bracket < 0 ? part : part[..bracket];
            if (name.Length > 0) node = node is JsonObject o && o.TryGetPropertyValue(name, out var v) ? v : null;
            if (bracket < 0 || node is null) continue;
            foreach (var pick in part[(bracket + 1)..^1].Split("]["))
            {
                if (node is not JsonArray list) return null;
                var eq = pick.IndexOf('=', StringComparison.Ordinal);
                node = int.TryParse(pick, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                    ? (index < list.Count ? list[index] : null)
                    : list.FirstOrDefault(e => At(e, pick[..eq])?.ToString() == pick[(eq + 1)..]);
                if (node is null) return null;
            }
        }
        return node;
    }

    private static void Set(JsonNode root, string path, double value)
    {
        var dot = path.LastIndexOf('.');
        var parent = (JsonObject)At(root, path[..dot])!;
        parent[path[(dot + 1)..]] = value;
    }
}
