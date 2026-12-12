// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests;

/// <summary>The runtime lists the messages the twin's documentation names.</summary>
public sealed class TwinCatalogueTests
{
    private static readonly string[] s_sides = ["Service", "Client"];


    [Theory]
    [InlineData("HidJoystick", "ReportAxis")]
    [InlineData("Camera", "ConfigZoomLevel")]
    [InlineData("Camera", "ReportCameraStatus")]
    [InlineData("CoordinateFrame", "ReportPositions")]
    [InlineData("MultiMount", "NotifyAxisRotations")]
    [InlineData("MultiMount", "ReportAxisRotations")]
    public async Task Runtime_ListsTheTwinsMessage(string service, string message)
    {
        await using var twin = await Twin.OpenAsync(needsTwin: false);

        var services = await twin.Plugin.DiscoverAsync(Twin.Url, false, TestContext.Current.CancellationToken);
        var iface = twin.Plugin.EndpointFor(Twin.Url, service);

        Assert.Contains(services.Single(s => s.Name == service).Methods, m => m.Name == message);
        var found = iface!.Sendable(message);
        var line = $"{service}: {(found is null ? message + " (received)" : Twin.Describe(found))}";
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, $"twin-catalogue-{service}-{message}.txt"), line, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// #16: the sample's drone preset shows the drone on Bowire's map, its
    /// position and course from CoordinateFrame/ReportPositions, and the
    /// whole preset reads without a configuration problem.
    /// </summary>
    [Fact]
    public async Task Sample_DronePreset_ShowsTheDroneOnTheMap()
    {
        await using var twin = await Twin.OpenAsync(needsTwin: false);

        var drone = ((Kuestenlogik.Bowire.Control.IBowireControlPresets)twin.Plugin).GetControlPresets().Single(p => p.Id == "drone");

        var map = Assert.Single(drone.Elements, e => e.Kind == "kuestenlogik.map");
        var feeds = drone.Feeds!.Where(f => f.Element == map.Id).ToList();
        Assert.Equal(["latitude", "longitude", "heading"], feeds.Select(f => f.Value));
        Assert.All(feeds, f => Assert.Equal(("CoordinateFrame", "ReportPositions"), (f.Service, f.Method)));
        Assert.Equal("course", feeds[2].Derive);
        Assert.DoesNotContain("ControlPresets", twin.Plugin.Description, StringComparison.Ordinal);
    }

    /// <summary>
    /// The sample's drone preset puts pitch and roll on its first stick and
    /// lift and yaw on the second, on screen and on the gamepad (axes 0 and 1
    /// are its left stick).
    /// </summary>
    [Fact]
    public async Task Sample_DronePreset_PutsPitchAndRollFirst()
    {
        await using var twin = await Twin.OpenAsync(needsTwin: false);

        var drone = ((Kuestenlogik.Bowire.Control.IBowireControlPresets)twin.Plugin).GetControlPresets().Single(p => p.Id == "drone");

        string InputOf(string binding) => drone.Bindings.Single(b => b.Id == binding).Input;
        Assert.Equal(["Pitch / roll", "Lift / yaw"], drone.Elements.Take(2).Select(e => e.Label));
        Assert.Equal(("left.x", "left.y"), (InputOf("lateral"), InputOf("forward")));
        Assert.Equal(("right.x", "right.y"), (InputOf("yaw"), InputOf("lift")));
        Assert.Contains(drone.Gamepad!, g => g is { Input: "left.y", Index: 1 });
    }

    /// <summary>
    /// #20: the gimbal stick sends a third of the axis range (the twin turns
    /// at up to 120 °/s); buttons turn the gimbal to a direction relative to
    /// the drone (yaw only) and to a tilt (pitch only) through
    /// MultiMount/NotifyAxisRotations, so each keeps the other axis.
    /// </summary>
    [Fact]
    public async Task Sample_DronePreset_HasAGentleGimbalAndButtonsForDirectionAndTilt()
    {
        await using var twin = await Twin.OpenAsync(needsTwin: false);

        var drone = ((Kuestenlogik.Bowire.Control.IBowireControlPresets)twin.Plugin).GetControlPresets().Single(p => p.Id == "drone");

        Assert.All(drone.Bindings.Where(b => b.Id is "pan" or "tilt"), b => Assert.True(b.Max <= 0.35 && b.Min >= -0.35, $"{b.Id} sends {b.Min}..{b.Max}"));
        var sent = drone.Elements.Where(e => e.Kind == "button")
            .Select(e => Assert.Single(drone.Bindings, b => b.Input == e.Id))
            .Where(b => (b.Service, b.Method) == ("MultiMount", "NotifyAxisRotations"))
            .Select(b =>
            {
                Assert.False(b.DeadMan);
                Assert.Equal(b.Min, b.Max);
                using var template = System.Text.Json.JsonDocument.Parse(b.Template);
                var axis = Assert.Single(template.RootElement.GetProperty("AxisRotations").EnumerateArray());
                return (Axis: axis.GetProperty("AxisId").GetString(), Angle: b.Min);
            })
            .ToList();
        Assert.Equal([-90.0, 0, 90, 180], sent.Where(x => x.Axis == "Yaw").Select(x => x.Angle).Order());
        // The twin turns its camera by -pitch: a positive pitch looks down.
        Assert.Equal([0.0, 30, 60, 89], sent.Where(x => x.Axis == "Pitch").Select(x => x.Angle).Order());
        Assert.Contains(drone.Gamepad!, g => g.Source == "button" && drone.Bindings.Any(b => b.Input == g.Input && b.Method == "NotifyAxisRotations" && b.Min == 0 && b.Template.Contains("Yaw", StringComparison.Ordinal)));
    }

    // Open point (c) of slice 1: how endpoints shut down (R4). The plugin
    // disposes an endpoint whose runtime object is disposable; this states
    // whether the runtime's are.
    [Theory]
    [InlineData("HidJoystick")]
    [InlineData("Camera")]
    [InlineData("CoordinateFrame")]
    [InlineData("MultiMount")]
    public async Task Runtime_StatesWhetherEndpointsAreDisposable(string service)
    {
        await using var twin = await Twin.OpenAsync(needsTwin: false);

        var assembly = twin.Plugin.RuntimeAssembly!;
        var line = string.Join("; ", s_sides.Select(side =>
        {
            var type = assembly.GetType($"onboardapidotnet.M_{service}_{side}");
            return $"{side}: {(type is null ? "none" : typeof(IDisposable).IsAssignableFrom(type) ? "IDisposable" : "not disposable")}";
        }));
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, $"twin-dispose-{service}.txt"), $"{service}: {line}", TestContext.Current.CancellationToken);
    }
}
