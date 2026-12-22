// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Control;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Microsoft.Extensions.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests;

/// <summary>
/// The sample's presets as the plugin reads them, without the runtime: every entry reads,
/// and the drone's deck is laid out in groups (#21).
/// </summary>
public sealed class SamplePresetTests
{
    private static (IReadOnlyList<BowireControlPreset> Presets, List<string> Problems) Read()
    {
        var sample = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.twin.json")
            .Build();
        var problems = new List<string>();
        return (OnboardApiControlPresets.Bind(sample.GetSection(OnboardApiOptions.SectionName), problems, offers: null), problems);
    }

    private static BowireControlPreset Drone() => Read().Presets.Single(p => p.Id == "drone");

    [Fact]
    public void Sample_EveryPresetEntry_Reads() => Assert.Empty(Read().Problems);

    [Fact]
    public void Sample_DronePreset_GroupsItsDeck()
    {
        var groups = Drone().Elements.GroupBy(e => e.Group).ToDictionary(g => g.Key ?? "", g => g.Select(e => e.Id).ToList());

        Assert.Equal(["Flight", "Gimbal and zoom", "Instruments", "Map"], groups.Keys);
        Assert.Equal(["left", "right"], groups["Flight"]);
        Assert.Equal(["altitude", "attitude", "climb", "course", "speed"], groups["Instruments"].Order(StringComparer.Ordinal));
        Assert.Equal(["map"], groups["Map"]);
    }

    [Fact]
    public void Sample_DronePreset_PutsGimbalAndZoomInRowsOfTheirOwn()
    {
        var rows = Drone().Elements.Where(e => e.Group == "Gimbal and zoom")
            .GroupBy(e => e.Row)
            .ToDictionary(r => r.Key, r => r.OrderBy(e => e.Column).Select(e => e.Id).ToList());

        Assert.Equal(["gimbal", "zoom"], rows[1]);
        Assert.Equal(["gimbal-left", "gimbal-front", "gimbal-right", "gimbal-back"], rows[2]);
        Assert.Equal(["tilt-level", "tilt-30", "tilt-60", "tilt-down"], rows[3]);
    }

    [Fact]
    public void Sample_DronePreset_PlacesEveryElementOnce()
        => Assert.All(Drone().Elements.GroupBy(e => (e.Group, e.Row, e.Column)), place => Assert.Single(place));
}
