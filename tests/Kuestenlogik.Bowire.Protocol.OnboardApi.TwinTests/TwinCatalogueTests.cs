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
