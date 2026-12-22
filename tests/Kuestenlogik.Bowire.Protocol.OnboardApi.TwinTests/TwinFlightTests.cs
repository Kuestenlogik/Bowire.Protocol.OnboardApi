// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests;

/// <summary>
/// The twin flies, zooms and turns its gimbal from Bowire's sends, and
/// reports back. Every wait is bounded by <c>TwinTests:DeadlineSeconds</c>.
/// The twin's README documents what it receives (axes 0–6, rotations, zoom
/// 0–7), not what it reports: a test that sees no report fails saying so.
/// </summary>
[Collection(TheDrone.Name)]
public sealed class TwinFlightTests
{
    private const string Stick = "HidJoystick";
    private const string Positions = "CoordinateFrame";
    private const string Camera = "Camera";
    private const string Mount = "MultiMount";

    // README: 0 left/right, 1 forward/backward, 2 yaw, 3 down/up.
    private const int UpDown = 3;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Note(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        TestContext.Current.SendDiagnosticMessage(line);
    }

    private static Task Axis(Twin twin, int index, double value)
        => twin.SendAsync(Stick, "ReportAxis", twin.Json(Stick, "ReportAxis", (uint)index, value, false), Ct);

    /// <summary>
    /// A joystick reports its axes at a steady rate while it is deflected;
    /// this plays one until <paramref name="release"/> is cancelled.
    /// </summary>
    private static async Task Deflect(Twin twin, int index, double value, CancellationToken release)
    {
        using var rate = new PeriodicTimer(TimeSpan.FromMilliseconds(twin.Settings.GetValue<int>("AxisReportIntervalMs")));
        try
        {
            do await Axis(twin, index, value);
            while (await rate.WaitForNextTickAsync(release));
        }
        catch (OperationCanceledException) when (release.IsCancellationRequested)
        {
        }
    }

    /// <summary>Every number in a frame part, in document order.</summary>
    private static List<double> Numbers(JsonElement element)
    {
        var numbers = new List<double>();
        void Walk(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Number: numbers.Add(e.GetDouble()); break;
                case JsonValueKind.Object: foreach (var p in e.EnumerateObject()) Walk(p.Value); break;
                case JsonValueKind.Array: foreach (var i in e.EnumerateArray()) Walk(i); break;
            }
        }
        Walk(element);
        return numbers;
    }

    /// <summary>The largest change of any coordinate; infinite when the shape changed.</summary>
    private static double Distance(List<double> a, List<double> b)
        => a.Count != b.Count ? double.PositiveInfinity : a.Zip(b, (x, y) => Math.Abs(x - y)).DefaultIfEmpty(0).Max();

    /// <summary>
    /// KeyId, the coordinates (every number of the PositionList except its
    /// Timestamp and Uncertainty) and the time the position was valid, in
    /// seconds since the epoch, of a ReportPositions frame.
    /// </summary>
    private static (string Key, List<double> Position, double? Time) Position(JsonElement frame)
    {
        var list = frame.GetProperty("PositionList");
        var coordinates = new List<double>();
        void Walk(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Number: coordinates.Add(e.GetDouble()); break;
                case JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject())
                        if (p.Name is not ("Timestamp" or "Uncertainty")) Walk(p.Value);
                    break;
                case JsonValueKind.Array: foreach (var item in e.EnumerateArray()) Walk(item); break;
            }
        }
        Walk(list);
        var stamp = Find(list, "Timestamp") is { } t ? Numbers(t) : [];
        double? time = stamp.Count >= 2 ? stamp[0] + stamp[1] / 1e9 : stamp.Count == 1 ? stamp[0] : null;
        return (frame.GetProperty("KeyId").ToString(), coordinates, time);
    }

    /// <summary>
    /// The next position of the twin's drone: a frame whose KeyId starts with
    /// the configured prefix and that was valid after <paramref name="since"/>.
    /// The datamodel says KeyId identifies the moving entity; the twin sends a
    /// new KeyId with every frame (2819 frames, 2819 keys on 2026-12-10) and
    /// replays an old sample to a new subscriber, so neither the whole key nor
    /// the first frame can be trusted (#13).
    /// </summary>
    private static async Task<(string Key, List<double> Position)> NextDroneAsync(Twin twin, Frames frames, double since)
    {
        var prefix = twin.Settings.GetValue<string>("DroneKeyPrefix") ?? "";
        while (true)
        {
            var (key, position, time) = Position(await frames.NextAsync(twin.Deadline));
            if (key.StartsWith(prefix, StringComparison.Ordinal) && (time is null || time >= since)) return (key, position);
        }
    }

    private static double Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    private static string Show(List<double> numbers)
        => "[" + string.Join(", ", numbers.Select(n => n.ToString("0.###", CultureInfo.InvariantCulture))) + "]";

    /// <summary>
    /// Deflects the up axis until some reported entity has moved by
    /// <c>MinMovement</c> from where it was first seen; returns that entity.
    /// </summary>
    private static async Task<(string Key, List<double> Position)> Climb(Twin twin, Frames frames)
    {
        var since = Now();
        var min = twin.Settings.GetValue<double>("MinMovement");
        using var release = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var stick = Deflect(twin, UpDown, twin.Settings.GetValue<double>("AxisValue"), release.Token);
        try
        {
            using var deadline = new CancellationTokenSource(twin.Deadline);
            List<double>? start = null;
            while (true)
            {
                var (key, position) = await NextDroneAsync(twin, frames, since);
                start ??= position;
                Assert.False(deadline.IsCancellationRequested,
                    $"The drone did not move by {min} within {twin.Deadline.TotalSeconds:0} s: {Show(start)} -> {Show(position)}");
                if (Distance(start, position) >= min)
                {
                    Note($"The drone moved {Show(start)} -> {Show(position)}");
                    return (key, position);
                }
            }
        }
        finally
        {
            await release.CancelAsync();
            await stick;
        }
    }

    [Fact]
    public async Task Stick_ReportAxis_MovesTheDrone()
    {
        await using var twin = await Twin.OpenAsync(flies: true);
        await using var frames = await twin.SubscribeAsync(Positions, "ReportPositions", Ct);
        try
        {
            await Climb(twin, frames);
        }
        finally
        {
            await Axis(twin, UpDown, 0);
        }
    }

    // Open point (b) of slice 1: when the stick stops reporting, does the
    // twin hold the last axis value or fall back to zero? It passes either
    // way and states which; slice 2's dead man needs the answer.
    [Fact]
    public async Task Stick_NoFurtherReports_HoldOrFallBackIsRecorded()
    {
        await using var twin = await Twin.OpenAsync(flies: true);
        await using var frames = await twin.SubscribeAsync(Positions, "ReportPositions", Ct);
        var still = twin.Settings.GetValue<double>("StillMovement");
        var quiet = TimeSpan.FromSeconds(twin.Settings.GetValue<double>("QuietSeconds"));
        try
        {
            var (_, previous) = await Climb(twin, frames); // the stick is released here, no zero sent
            var moving = 0;
            var watched = 0;
            // Other entities keep reporting; the drone is silent when none of
            // its own frames came for the quiet time.
            var sinceOwn = System.Diagnostics.Stopwatch.StartNew();
            while (watched < twin.FramesWithoutReports)
            {
                if (sinceOwn.Elapsed >= quiet || await frames.TryNextAsync(quiet - sinceOwn.Elapsed) is not { } frame)
                {
                    Note($"Without further reports the drone went silent after {watched} frames ({moving} still moving): the twin falls back to zero and reports only changes.");
                    return;
                }
                var (k, p, _) = Position(frame);
                if (!k.StartsWith(twin.Settings.GetValue<string>("DroneKeyPrefix") ?? "", StringComparison.Ordinal)) continue;
                sinceOwn.Restart();
                watched++;
                if (Distance(previous, p) > still) moving++;
                previous = p;
            }
            Note(moving < watched / 2
                ? $"Without further reports the drone stopped: {moving} of {watched} frames still moved. The twin falls back to zero (or decays)."
                : $"Without further reports the drone kept moving: {moving} of {watched} frames moved. The twin holds the last axis value.");
        }
        finally
        {
            await Axis(twin, UpDown, 0);
        }
    }

    /// <summary>The first object under a property named <paramref name="name"/>, at any depth.</summary>
    private static JsonElement? Find(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in element.EnumerateObject())
            {
                if (p.Name == name) return p.Value;
                if (Find(p.Value, name) is { } found) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (Find(item, name) is { } found) return found;
        }
        return null;
    }

    // The datamodel puts the zoom into CameraStatusType.ZoomState.Level.
    [Fact]
    public async Task Camera_ConfigZoomLevel_IsReported()
    {
        await using var twin = await Twin.OpenAsync(flies: true);
        await using var frames = await twin.SubscribeAsync(Camera, "ReportCameraStatus", Ct);
        var target = twin.Settings.GetValue<double>("ZoomLevel");
        var seen = new List<string>();
        try
        {
            await twin.SendAsync(Camera, "ConfigZoomLevel", twin.Json(Camera, "ConfigZoomLevel", target), Ct);
            using var deadline = new CancellationTokenSource(twin.Deadline);
            while (true)
            {
                Assert.False(deadline.IsCancellationRequested,
                    $"No ReportCameraStatus with ZoomState.Level {target} within {twin.Deadline.TotalSeconds:0} s. Levels seen: {string.Join(", ", seen)}");
                var frame = await frames.NextAsync(twin.Deadline);
                var level = Find(frame, "ZoomState") is { } state && Find(state, "Level") is { } l ? Numbers(l).FirstOrDefault(double.NaN) : double.NaN;
                seen.Add(level.ToString("0.###", CultureInfo.InvariantCulture));
                if (Math.Abs(level - target) < 0.05)
                {
                    Note($"Camera reports ZoomState.Level {level}");
                    return;
                }
            }
        }
        finally
        {
            await twin.SendAsync(Camera, "ConfigZoomLevel", twin.Json(Camera, "ConfigZoomLevel", twin.Settings.GetValue<double>("ZoomRestore")), Ct);
        }
    }

    // The documentation's prefix table puts NotifyAxisRotations client to
    // service: Bowire, as a MultiMount client, turns the gimbal with it
    // (README: relative angles); the twin may report the rotations back.
    [Fact]
    public async Task MultiMount_NotifyAxisRotations_IsReportedBack()
    {
        await using var twin = await Twin.OpenAsync(flies: true);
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
