// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests;

/// <summary>
/// The twin flies, zooms and turns its gimbal from Bowire's sends, and
/// reports back. Every wait is a handshake on the twin's own reports, bounded
/// by <c>TwinTests:DeadlineSeconds</c>.
/// </summary>
public sealed class TwinFlightTests
{
    private const string Stick = "HidJoystick";
    private const string Positions = "CoordinateFrame";
    private const string Camera = "Camera";
    private const string Mount = "MultiMount";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Note(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        TestContext.Current.SendDiagnosticMessage(line);
    }

    private static Task Axis(Twin twin, int index, double value)
        => twin.SendAsync(Stick, "ReportAxis", twin.Json(Stick, "ReportAxis", (uint)index, value, false), Ct);

    /// <summary>The reported entity (the first parameter, KeyId) and its positions.</summary>
    private static (string Key, string Position) Position(JsonElement frame)
    {
        var props = frame.EnumerateObject().ToList();
        return (props[0].Value.ToString(), props[1].Value.GetRawText());
    }

    /// <summary>Reads frames until one entity reports the same position twice in a row, and returns it.</summary>
    private static async Task<(string Key, string Position)> Stationary(Frames frames, Twin twin)
    {
        var last = new Dictionary<string, string>(StringComparer.Ordinal);
        using var deadline = new CancellationTokenSource(twin.Deadline);
        while (true)
        {
            deadline.Token.ThrowIfCancellationRequested();
            var (key, position) = Position(await frames.NextAsync(twin.Deadline));
            if (last.TryGetValue(key, out var before) && before == position) return (key, position);
            last[key] = position;
        }
    }

    /// <summary>The next position of <paramref name="key"/> that differs from <paramref name="position"/>.</summary>
    private static async Task<string> Moved(Frames frames, Twin twin, string key, string position)
    {
        using var deadline = new CancellationTokenSource(twin.Deadline);
        while (true)
        {
            deadline.Token.ThrowIfCancellationRequested();
            var (k, p) = Position(await frames.NextAsync(twin.Deadline));
            if (k == key && p != position) return p;
        }
    }

    [Fact]
    public async Task Stick_ReportAxis_MovesTheDrone()
    {
        await using var twin = await Twin.OpenAsync();
        await using var frames = await twin.SubscribeAsync(Positions, "ReportPositions", Ct);
        var (key, still) = await Stationary(frames, twin);

        try
        {
            await Axis(twin, 1, 0.5); // forward
            var moved = await Moved(frames, twin, key, still);
            Note($"Drone '{key}' moved: {still} -> {moved}");
        }
        finally
        {
            await Axis(twin, 1, 0);
        }
    }

    // Open point (b) of slice 1: after one report and no more, does the twin
    // hold the last axis value or fall back to zero? It passes either way
    // and states which; slice 2's dead man needs the answer.
    [Fact]
    public async Task Stick_NoFurtherReports_HoldOrFallBackIsRecorded()
    {
        await using var twin = await Twin.OpenAsync();
        await using var frames = await twin.SubscribeAsync(Positions, "ReportPositions", Ct);
        var (key, still) = await Stationary(frames, twin);

        try
        {
            await Axis(twin, 0, 0.5); // one report to the right, then silence
            var previous = await Moved(frames, twin, key, still);
            var changes = 0;
            var watched = 0;
            while (watched < twin.FramesWithoutReports)
            {
                var (k, p) = Position(await frames.NextAsync(twin.Deadline));
                if (k != key) continue;
                watched++;
                if (p != previous) changes++;
                previous = p;
            }
            var lastHalfStill = changes < twin.FramesWithoutReports / 2;
            Note(lastHalfStill
                ? $"Without further reports the drone stopped: {changes} of {watched} frames still moved. The twin falls back to zero (or decays)."
                : $"Without further reports the drone kept moving: {changes} of {watched} frames moved. The twin holds the last axis value.");
        }
        finally
        {
            await Axis(twin, 0, 0);
        }
    }

    /// <summary>The first number under a property named <paramref name="name"/>, at any depth, or <c>null</c>.</summary>
    private static double? Find(JsonElement element, string name)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in element.EnumerateObject())
                {
                    if (p.Name == name)
                    {
                        var v = p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() > 0 ? p.Value[0] : p.Value;
                        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
                    }
                    if (Find(p.Value, name) is { } found) return found;
                }
                return null;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    if (Find(item, name) is { } found) return found;
                return null;
            default:
                return null;
        }
    }

    [Fact]
    public async Task Camera_ConfigZoomLevel_IsReported()
    {
        await using var twin = await Twin.OpenAsync();
        await using var frames = await twin.SubscribeAsync(Camera, "ReportCameraStatus", Ct);

        try
        {
            await twin.SendAsync(Camera, "ConfigZoomLevel", twin.Json(Camera, "ConfigZoomLevel", 3.0), Ct);
            using var deadline = new CancellationTokenSource(twin.Deadline);
            double? zoom;
            do
            {
                deadline.Token.ThrowIfCancellationRequested();
                zoom = Find(await frames.NextAsync(twin.Deadline), "ZoomLevel");
            }
            while (zoom is null || Math.Abs(zoom.Value - 3.0) > 0.05);
            Note($"Camera reports ZoomLevel {zoom}");
        }
        finally
        {
            await twin.SendAsync(Camera, "ConfigZoomLevel", twin.Json(Camera, "ConfigZoomLevel", 0.0), Ct);
        }
    }

    // The documentation's prefix table puts NotifyAxisRotations client to
    // service: Bowire, as a MultiMount client, turns the gimbal with it, and
    // the twin reports the rotations back with ReportAxisRotations.
    [Fact]
    public async Task MultiMount_NotifyAxisRotations_IsReportedBack()
    {
        await using var twin = await Twin.OpenAsync();
        await using var frames = await twin.SubscribeAsync(Mount, "ReportAxisRotations", Ct);
        JsonNode Yaw(double angle) => new JsonArray(new JsonObject { ["AxisId"] = "Yaw", ["Angle"] = new JsonArray(angle) });

        try
        {
            await twin.SendAsync(Mount, "NotifyAxisRotations", twin.Json(Mount, "NotifyAxisRotations", "bowire-twin-test", Yaw(10)), Ct);
            var frame = await frames.NextAsync(twin.Deadline);
            Note($"MultiMount reports {frame.GetRawText()}");
            Assert.Contains("Yaw", frame.GetRawText(), StringComparison.Ordinal);
        }
        finally
        {
            await twin.SendAsync(Mount, "NotifyAxisRotations", twin.Json(Mount, "NotifyAxisRotations", "bowire-twin-test", Yaw(-10)), Ct);
        }
    }
}
