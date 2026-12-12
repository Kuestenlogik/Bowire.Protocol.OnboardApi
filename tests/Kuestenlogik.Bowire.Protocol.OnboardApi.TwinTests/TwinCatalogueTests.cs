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
    /// The sample's drone preset flies as a mode 2 controller: lift and yaw
    /// on the left stick, pitch and roll on the right, on screen and on the
    /// gamepad (axes 0 and 1 are its left stick).
    /// </summary>
    [Fact]
    public async Task Sample_DronePreset_FliesMode2()
    {
        await using var twin = await Twin.OpenAsync(needsTwin: false);

        var drone = ((Kuestenlogik.Bowire.Control.IBowireControlPresets)twin.Plugin).GetControlPresets().Single(p => p.Id == "drone");

        string InputOf(string binding) => drone.Bindings.Single(b => b.Id == binding).Input;
        Assert.Equal(("left.x", "left.y"), (InputOf("yaw"), InputOf("lift")));
        Assert.Equal(("right.x", "right.y"), (InputOf("lateral"), InputOf("forward")));
        Assert.Equal("Lift / yaw", drone.Elements.Single(e => e.Id == "left").Label);
        Assert.Equal("Pitch / roll", drone.Elements.Single(e => e.Id == "right").Label);
        Assert.Contains(drone.Gamepad!, g => g is { Input: "left.y", Index: 1 });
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
