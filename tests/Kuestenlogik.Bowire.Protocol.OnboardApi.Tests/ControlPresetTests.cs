// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Control;
using Kuestenlogik.Bowire.Semantics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>
/// Bowire #1185 / plugin #14: the control panel presets come from the plugin's
/// configuration, a binding the connections cannot send is named as a
/// configuration problem, and every bound value field is hinted as a control axis.
/// </summary>
public sealed class ControlPresetTests : IAsyncDisposable
{
    private const string P = "Bowire:Plugins:OnboardApi:ControlPresets:0";
    private readonly List<BowireOnboardApiProtocol> _plugins = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var plugin in _plugins) await plugin.DisposeAsync();
    }

    private BowireOnboardApiProtocol Plugin(Dictionary<string, string?> presets)
    {
        var values = new Dictionary<string, string?>
        {
            ["Bowire:Plugins:OnboardApi:RuntimePath"] = RuntimeLoaderTests.FakeFolder,
            ["Bowire:Plugins:OnboardApi:Connections:0:Name"] = "lab",
            ["Bowire:Plugins:OnboardApi:Connections:0:DomainId"] = "9",
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:Interface"] = "FakeStick",
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:InstanceName"] = Guid.NewGuid().ToString("N"),
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:Role"] = "Service",
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:1:Interface"] = "FakeCamera",
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:1:InstanceName"] = Guid.NewGuid().ToString("N"),
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:1:Role"] = "Client",
        };
        foreach (var (key, value) in presets) values[key] = value;
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build())
            .AddLogging()
            .BuildServiceProvider();
        var plugin = new BowireOnboardApiProtocol();
        plugin.Initialize(services);
        _plugins.Add(plugin);
        return plugin;
    }

    private static Dictionary<string, string?> Stick() => new()
    {
        [$"{P}:Id"] = "stick",
        [$"{P}:DisplayName"] = "Stick",
        [$"{P}:Elements:0:Id"] = "left",
        [$"{P}:Elements:0:Kind"] = "stick_spring",
        [$"{P}:Elements:0:Label"] = "Left stick",
        [$"{P}:Elements:1:Id"] = "zoom",
        [$"{P}:Elements:1:Kind"] = "stepper",
        [$"{P}:Elements:2:Id"] = "alt",
        [$"{P}:Elements:2:Kind"] = "gauge",
        [$"{P}:Bindings:0:Id"] = "roll",
        [$"{P}:Bindings:0:Input"] = "left.x",
        [$"{P}:Bindings:0:Service"] = "FakeStick",
        [$"{P}:Bindings:0:Method"] = "ReportAxis",
        [$"{P}:Bindings:0:Template"] = """{"Axis":{"KeyAxisIndex":0,"Value":0}}""",
        [$"{P}:Bindings:0:ValuePath"] = "Axis.Value",
        [$"{P}:Bindings:0:Min"] = "-1",
        [$"{P}:Bindings:0:Max"] = "1",
        [$"{P}:Bindings:0:Neutral"] = "0",
        [$"{P}:Bindings:0:DeadMan"] = "true",
        [$"{P}:Bindings:0:TargetKeyPath"] = "Axis.KeyAxisIndex",
        [$"{P}:Bindings:1:Id"] = "zoom",
        [$"{P}:Bindings:1:Input"] = "zoom",
        [$"{P}:Bindings:1:Service"] = "FakeCamera",
        [$"{P}:Bindings:1:Method"] = "ConfigZoomLevel",
        [$"{P}:Bindings:1:Template"] = """{"Level":{"Level":0}}""",
        [$"{P}:Bindings:1:ValuePath"] = "Level.Level",
        [$"{P}:Bindings:1:Min"] = "0",
        [$"{P}:Bindings:1:Max"] = "7.5",
        [$"{P}:Bindings:1:Neutral"] = "0",
        [$"{P}:Feeds:0:Id"] = "altitude",
        [$"{P}:Feeds:0:Element"] = "alt",
        [$"{P}:Feeds:0:Service"] = "FakeCamera",
        [$"{P}:Feeds:0:Method"] = "ReportZoomLevel",
        [$"{P}:Feeds:0:ValuePath"] = "Level.Level",
        [$"{P}:Feeds:0:Min"] = "0",
        [$"{P}:Feeds:0:Max"] = "7",
        [$"{P}:Feeds:0:Unit"] = "x",
        [$"{P}:Gamepad:0:Input"] = "left.y",
        [$"{P}:Gamepad:0:Source"] = "axis",
        [$"{P}:Gamepad:0:Index"] = "1",
        [$"{P}:Gamepad:0:Invert"] = "true",
        [$"{P}:Gamepad:1:Input"] = "zoom",
        [$"{P}:Gamepad:1:Source"] = "button",
        [$"{P}:Gamepad:1:Index"] = "12",
        [$"{P}:Gamepad:1:Step"] = "1",
    };

    [Fact]
    public void ControlPresets_AreReadFromConfiguration()
    {
        var plugin = Plugin(Stick());

        var preset = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets());

        Assert.Equal(("stick", "Stick"), (preset.Id, preset.DisplayName));
        Assert.Equal(
            [new BowireControlElement("left", "stick_spring", "Left stick"), new BowireControlElement("zoom", "stepper", "zoom"), new BowireControlElement("alt", "gauge", "alt")],
            preset.Elements);
        Assert.Equal(
            [
                new BowireControlBinding("roll", "left.x", "FakeStick", "ReportAxis", """{"Axis":{"KeyAxisIndex":0,"Value":0}}""", "Axis.Value", -1, 1, 0, true, "Axis.KeyAxisIndex"),
                new BowireControlBinding("zoom", "zoom", "FakeCamera", "ConfigZoomLevel", """{"Level":{"Level":0}}""", "Level.Level", 0, 7.5, 0, false, null),
            ],
            preset.Bindings);
        Assert.Equal([new BowireControlFeed("altitude", "alt", "FakeCamera", "ReportZoomLevel", "{}", "Level.Level", 0, 7, "x")], preset.Feeds!);
        Assert.Equal(
            [new BowireControlGamepadMapping("left.y", "axis", 1, Invert: true), new BowireControlGamepadMapping("zoom", "button", 12, Step: 1)],
            preset.Gamepad!);
        Assert.DoesNotContain("ControlPresets", plugin.Description, StringComparison.Ordinal);
    }

    /// <summary>A map whose route the target takes as a mission (plugin #23, Bowire #1208).</summary>
    private static Dictionary<string, string?> MapWithMission()
    {
        var config = Stick();
        const string M = $"{P}:Elements:3:Mission";
        config[$"{P}:Elements:3:Id"] = "map";
        config[$"{P}:Elements:3:Kind"] = "kuestenlogik.map";
        config[$"{M}:Store:Service"] = "FakeCamera";
        config[$"{M}:Store:Method"] = "ConfigZoomLevel";
        config[$"{M}:Store:Template"] = """{"KeyName":"route","Mission":{"Actions":[]}}""";
        config[$"{M}:WaypointsPath"] = "Mission.Actions";
        config[$"{M}:WaypointTemplate"] = """{"Waypoint":[{"Position":{"Ellipsoidal":[{"Latitude":0,"Longitude":0,"Altitude":[40]}]}}]}""";
        config[$"{M}:LatitudePath"] = "Waypoint[0].Position.Ellipsoidal[0].Latitude";
        config[$"{M}:LongitudePath"] = "Waypoint[0].Position.Ellipsoidal[0].Longitude";
        config[$"{M}:Perform:Service"] = "FakeCamera";
        config[$"{M}:Perform:Method"] = "ConfigZoomLevel";
        config[$"{M}:Perform:Template"] = """{"Name":"route","Mission":[]}""";
        config[$"{M}:Abort:Service"] = "FakeCamera";
        config[$"{M}:Abort:Method"] = "ConfigZoomLevel";
        config[$"{M}:Abort:Template"] = """{"Name":"route"}""";
        config[$"{M}:Status:Service"] = "FakeCamera";
        config[$"{M}:Status:Method"] = "ReportZoomLevel";
        config[$"{M}:Status:ValuePath"] = "Status.Info[Name=ActionIndex].LongValue[0]";
        config[$"{M}:Status:Match"] = "Status.Name=route";
        config[$"{M}:StatePath"] = "Status.Info[Name=State].StrValue";
        config[$"{M}:DoneStates:0"] = "Completed";
        config[$"{M}:StoppedStates:0"] = "Aborted";
        config[$"{M}:StoppedStates:1"] = "Refused";
        return config;
    }

    [Fact]
    public void ControlPresets_AMapsMission_IsReadFromConfiguration()
    {
        var plugin = Plugin(MapWithMission());

        var preset = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets());

        var mission = preset.Elements.Single(e => e.Id == "map").Mission;
        Assert.NotNull(mission);
        Assert.Equal(new BowireControlMissionCall("FakeCamera", "ConfigZoomLevel", """{"KeyName":"route","Mission":{"Actions":[]}}"""), mission.Store);
        Assert.Equal(new BowireControlMissionCall("FakeCamera", "ConfigZoomLevel", """{"Name":"route","Mission":[]}"""), mission.Perform);
        Assert.Equal(new BowireControlMissionCall("FakeCamera", "ConfigZoomLevel", """{"Name":"route"}"""), mission.Abort);
        Assert.Equal(("Mission.Actions", "Waypoint[0].Position.Ellipsoidal[0].Latitude", "Waypoint[0].Position.Ellipsoidal[0].Longitude"),
            (mission.WaypointsPath, mission.LatitudePath, mission.LongitudePath));
        Assert.Null(mission.AltitudePath);
        Assert.Equal(
            new BowireControlFeed("map-mission", "map", "FakeCamera", "ReportZoomLevel", "{}", "Status.Info[Name=ActionIndex].LongValue[0]", 0, 0, null, "Status.Name=route"),
            mission.Status);
        Assert.Equal("Status.Info[Name=State].StrValue", mission.StatePath);
        Assert.Equal(["Completed"], mission.DoneStates!);
        Assert.Equal(["Aborted", "Refused"], mission.StoppedStates!);
        Assert.False(mission.ContinuesWithoutOperator);
        Assert.DoesNotContain("Mission", plugin.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Perform:Method", "ConfigNothing", "FakeCamera/ConfigNothing")]
    [InlineData("Status:Service", "FakeRadar", "FakeRadar/ReportZoomLevel")]
    [InlineData("StatePath", "", "StatePath is missing")]
    [InlineData("Abort:Service", "", "Abort:Service is missing")]
    public void ControlPresets_AMissionThatCannotBeUsed_IsLeftOutAndNamed(string key, string value, string named)
    {
        var config = MapWithMission();
        config[$"{P}:Elements:3:Mission:{key}"] = value;

        var plugin = Plugin(config);

        var map = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets()).Elements.Single(e => e.Id == "map");
        Assert.Null(map.Mission);
        Assert.Contains(named, plugin.Description, StringComparison.Ordinal);
        Assert.Contains($"The mission of {P}:Elements:3:Mission is left out", plugin.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void ControlPresets_ABindingToAnUnknownServiceOrMethod_IsReportedAsAConfigurationProblem()
    {
        var config = Stick();
        config[$"{P}:Bindings:0:Method"] = "ReportNothing";
        config[$"{P}:Bindings:1:Service"] = "FakeRadar";
        config[$"{P}:Feeds:0:Method"] = "ReportElsewhere";
        config[$"{P}:Bindings:2:Id"] = "broken";
        config[$"{P}:Bindings:2:Input"] = "left.y";

        var plugin = Plugin(config);

        var preset = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets());
        Assert.Empty(preset.Bindings);
        Assert.Empty(preset.Feeds!);
        Assert.Contains($"{P}:Bindings:0", plugin.Description, StringComparison.Ordinal);
        Assert.Contains("FakeStick/ReportNothing", plugin.Description, StringComparison.Ordinal);
        Assert.Contains($"{P}:Bindings:1", plugin.Description, StringComparison.Ordinal);
        Assert.Contains("FakeRadar/ConfigZoomLevel", plugin.Description, StringComparison.Ordinal);
        Assert.Contains($"{P}:Feeds:0", plugin.Description, StringComparison.Ordinal);
        Assert.Contains($"{P}:Bindings:2:Service is missing", plugin.Description, StringComparison.Ordinal);
    }

    /// <summary>
    /// Plugin #15: an instrument row. An instrument is an element of an extension's
    /// kind (a dotted name); each of its feeds names the value it fills, and a feed
    /// can derive a rate, or a ground speed or course from a latitude and longitude.
    /// </summary>
    private static Dictionary<string, string?> Instruments()
    {
        var config = Stick();
        config[$"{P}:Elements:3:Id"] = "att";
        config[$"{P}:Elements:3:Kind"] = "kuestenlogik.attitude";
        config[$"{P}:Elements:3:Label"] = "Attitude";
        config[$"{P}:Elements:4:Id"] = "hdg";
        config[$"{P}:Elements:4:Kind"] = "kuestenlogik.heading";
        config[$"{P}:Feeds:1:Id"] = "roll";
        config[$"{P}:Feeds:1:Element"] = "att";
        config[$"{P}:Feeds:1:Value"] = "roll";
        config[$"{P}:Feeds:1:Service"] = "FakeCamera";
        config[$"{P}:Feeds:1:Method"] = "ReportZoomLevel";
        config[$"{P}:Feeds:1:ValuePath"] = "Level.Level";
        config[$"{P}:Feeds:1:Min"] = "-180";
        config[$"{P}:Feeds:1:Max"] = "180";
        config[$"{P}:Feeds:2:Id"] = "course";
        config[$"{P}:Feeds:2:Element"] = "hdg";
        config[$"{P}:Feeds:2:Value"] = "heading";
        config[$"{P}:Feeds:2:Service"] = "FakeCamera";
        config[$"{P}:Feeds:2:Method"] = "ReportZoomLevel";
        config[$"{P}:Feeds:2:ValuePath"] = "Position.Latitude";
        config[$"{P}:Feeds:2:Derive"] = "course";
        config[$"{P}:Feeds:2:LongitudePath"] = "Position.Longitude";
        config[$"{P}:Feeds:2:Min"] = "0";
        config[$"{P}:Feeds:2:Max"] = "360";
        config[$"{P}:Feeds:3:Id"] = "climb";
        config[$"{P}:Feeds:3:Element"] = "alt";
        config[$"{P}:Feeds:3:Service"] = "FakeCamera";
        config[$"{P}:Feeds:3:Method"] = "ReportZoomLevel";
        config[$"{P}:Feeds:3:ValuePath"] = "Level.Level";
        config[$"{P}:Feeds:3:Derive"] = "rate";
        config[$"{P}:Feeds:3:Min"] = "-10";
        config[$"{P}:Feeds:3:Max"] = "10";
        return config;
    }

    [Fact]
    public void ControlPresets_AnInstrumentRow_KeepsValueDerivationAndLongitude()
    {
        var plugin = Plugin(Instruments());

        var preset = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets());

        Assert.Contains(new BowireControlElement("att", "kuestenlogik.attitude", "Attitude"), preset.Elements);
        Assert.Contains(new BowireControlElement("hdg", "kuestenlogik.heading", "hdg"), preset.Elements);
        Assert.Equal(
            [
                new BowireControlFeed("altitude", "alt", "FakeCamera", "ReportZoomLevel", "{}", "Level.Level", 0, 7, "x"),
                new BowireControlFeed("roll", "att", "FakeCamera", "ReportZoomLevel", "{}", "Level.Level", -180, 180) { Value = "roll" },
                new BowireControlFeed("course", "hdg", "FakeCamera", "ReportZoomLevel", "{}", "Position.Latitude", 0, 360)
                {
                    Value = "heading", Derive = BowireControlFeedDerivations.Course, LongitudePath = "Position.Longitude",
                },
                new BowireControlFeed("climb", "alt", "FakeCamera", "ReportZoomLevel", "{}", "Level.Level", -10, 10) { Derive = BowireControlFeedDerivations.Rate },
            ],
            preset.Feeds!);
        Assert.DoesNotContain("ControlPresets", plugin.Description, StringComparison.Ordinal);
    }

    // #26: a map flies its route on stick input with its guidance (Bowire #1207);
    // an element read without it answered that the cockpit cannot fly a route.
    private static Dictionary<string, string?> Flown()
    {
        var config = Stick();
        config[$"{P}:Elements:3:Id"] = "map";
        config[$"{P}:Elements:3:Kind"] = "kuestenlogik.map";
        config[$"{P}:Elements:3:Guidance:Forward:Input"] = "left.y";
        config[$"{P}:Elements:3:Guidance:Lateral:Input"] = "left.x";
        config[$"{P}:Elements:3:Guidance:Yaw:Input"] = "right.x";
        config[$"{P}:Elements:3:Guidance:Vertical:Input"] = "right.y";
        config[$"{P}:Elements:3:Guidance:Vertical:Invert"] = "true";
        config[$"{P}:Elements:3:Guidance:FullSpeedMps"] = "15";
        config[$"{P}:Elements:3:Guidance:FullYawDegPerS"] = "90";
        config[$"{P}:Elements:3:Guidance:FullClimbMps"] = "5";
        config[$"{P}:Elements:3:Guidance:SpeedLimitMps"] = "10";
        config[$"{P}:Elements:3:Guidance:ArrivalToleranceM"] = "4";
        config[$"{P}:Elements:3:Guidance:SlowdownM"] = "25";
        config[$"{P}:Elements:3:Guidance:YawFullAtDeg"] = "45";
        return config;
    }

    [Fact]
    public void ControlPresets_AMapsGuidance_IsReadWithItsAxesAndNumbers()
    {
        var plugin = Plugin(Flown());

        var preset = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets());

        var map = Assert.Single(preset.Elements, e => e.Id == "map");
        Assert.Equal(new BowireControlGuidance
        {
            Forward = new BowireControlGuidanceAxis("left.y"),
            Lateral = new BowireControlGuidanceAxis("left.x"),
            Yaw = new BowireControlGuidanceAxis("right.x"),
            Vertical = new BowireControlGuidanceAxis("right.y", Invert: true),
            FullSpeedMps = 15, FullYawDegPerS = 90, FullClimbMps = 5, SpeedLimitMps = 10,
            ArrivalToleranceM = 4, SlowdownM = 25, YawFullAtDeg = 45,
        }, map.Guidance);
        Assert.Null(Assert.Single(preset.Elements, e => e.Id == "left").Guidance);
        Assert.DoesNotContain("ControlPresets", plugin.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void ControlPresets_AGuidanceNumberThatIsNoNumber_IsReportedAndTheMapKeptWithoutGuidance()
    {
        var config = Flown();
        config[$"{P}:Elements:3:Guidance:FullSpeedMps"] = "fast";

        var plugin = Plugin(config);

        var preset = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets());
        Assert.Null(Assert.Single(preset.Elements, e => e.Id == "map").Guidance);
        Assert.Contains($"{P}:Elements:3:Guidance:FullSpeedMps", plugin.Description, StringComparison.Ordinal);
        Assert.Contains("'fast'", plugin.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void ControlPresets_AnElementOfAnUnknownKind_IsReportedAsAConfigurationProblem()
    {
        var config = Instruments();
        config[$"{P}:Elements:3:Kind"] = "horizon";

        var plugin = Plugin(config);

        var preset = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets());
        Assert.DoesNotContain(preset.Elements, e => e.Id == "att");
        Assert.DoesNotContain(preset.Feeds!, f => f.Id == "roll");
        Assert.Contains($"{P}:Elements:3:Kind", plugin.Description, StringComparison.Ordinal);
        Assert.Contains("'horizon'", plugin.Description, StringComparison.Ordinal);
    }

    /// <summary>#19: a feed's TimePath, so derivations run over the time the target took the sample.</summary>
    [Fact]
    public void ControlPresets_AFeedsTimePath_IsRead()
    {
        var config = Stick();
        config[$"{P}:Feeds:0:TimePath"] = "Level.Stamp";

        var plugin = Plugin(config);

        var feed = Assert.Single(Assert.Single(((IBowireControlPresets)plugin).GetControlPresets()).Feeds!);
        Assert.Equal("Level.Stamp", feed.TimePath);
    }

    /// <summary>#21: an element's group and its row and column there (Bowire #1203, #1204).</summary>
    [Fact]
    public void ControlPresets_AnElementsGroupRowAndColumn_AreRead()
    {
        var config = Stick();
        config[$"{P}:Elements:0:Group"] = "Flight";
        config[$"{P}:Elements:0:Row"] = "1";
        config[$"{P}:Elements:0:Column"] = "2";

        var plugin = Plugin(config);

        var elements = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets()).Elements;
        Assert.Equal(("Flight", 1, 2), (elements[0].Group, elements[0].Row, elements[0].Column));
        Assert.Equal((null, 0, 0), (elements[1].Group, elements[1].Row, elements[1].Column));
        Assert.DoesNotContain("ControlPresets", plugin.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Row", "first")]
    [InlineData("Column", "-1")]
    public void ControlPresets_ARowOrColumnThatIsNoPlace_IsReportedAndTheElementLeftOut(string key, string value)
    {
        var config = Stick();
        config[$"{P}:Elements:1:{key}"] = value;

        var plugin = Plugin(config);

        var preset = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets());
        Assert.DoesNotContain(preset.Elements, e => e.Id == "zoom");
        Assert.Contains($"{P}:Elements:1:{key} must be a whole number", plugin.Description, StringComparison.Ordinal);
    }

    /// <summary>#32: a binding that sends a choice as text (Bowire #1246), such as a camera's channel.</summary>
    [Fact]
    public void ControlPresets_ABindingsChoices_AreRead()
    {
        var config = Stick();
        config[$"{P}:Bindings:1:Choices:0"] = "Daylight";
        config[$"{P}:Bindings:1:Choices:1"] = "Infrared";
        config[$"{P}:Bindings:1:Max"] = "1";

        var plugin = Plugin(config);

        var bindings = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets()).Bindings;
        Assert.Equal(["Daylight", "Infrared"], bindings[1].Choices!);
        Assert.Null(bindings[0].Choices);
        Assert.DoesNotContain("ControlPresets", plugin.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Max", "7.5")]
    [InlineData("Max", "2")]
    [InlineData("Neutral", "-1")]
    public void ControlPresets_ChoicesWithARangeOutsideTheirIndices_AreReportedAndTheBindingLeftOut(string key, string value)
    {
        var config = Stick();
        config[$"{P}:Bindings:1:Choices:0"] = "Daylight";
        config[$"{P}:Bindings:1:Choices:1"] = "Infrared";
        config[$"{P}:Bindings:1:Max"] = "1";
        config[$"{P}:Bindings:1:{key}"] = value;

        var plugin = Plugin(config);

        var preset = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets());
        Assert.DoesNotContain(preset.Bindings, b => b.Id == "zoom");
        Assert.Contains($"{P}:Bindings:1 has 2 choices", plugin.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1:Value", null, "1:Value is missing")]
    [InlineData("0:Value", "level", "0:Value")]
    [InlineData("3:Derive", "acceleration", "3:Derive")]
    [InlineData("2:LongitudePath", null, "2:LongitudePath is missing")]
    [InlineData("3:LongitudePath", "Position.Longitude", "3:LongitudePath")]
    public void ControlPresets_AFeedThatCannotFillItsElement_IsReportedAsAConfigurationProblem(string key, string? value, string named)
    {
        var config = Instruments();
        config[$"{P}:Feeds:{key}"] = value;

        var plugin = Plugin(config);

        var preset = Assert.Single(((IBowireControlPresets)plugin).GetControlPresets());
        Assert.Equal(3, preset.Feeds!.Count);
        Assert.Contains($"{P}:Feeds:{named}", plugin.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void SchemaHints_MarkTheAxisValueAsControlAxis()
    {
        var plugin = Plugin(Stick());
        Assert.IsAssignableFrom<IBowireSchemaHints>(plugin);

        var axis = Assert.Single(plugin.GetSchemaHints("FakeStick", "ReportAxis"));
        var zoom = Assert.Single(plugin.GetSchemaHints("FakeCamera", "ConfigZoomLevel"));

        Assert.Equal(new AnnotationKey("FakeStick", "ReportAxis", AnnotationKey.Wildcard, "$.Axis.Value"), axis.Key);
        Assert.Equal(BuiltInSemanticTags.ControlAxis, axis.Semantic);
        Assert.Equal(AnnotationSource.Plugin, axis.Source);
        Assert.Equal("$.Level.Level", zoom.Key.JsonPath);
        Assert.Empty(plugin.GetSchemaHints("FakeCamera", "CmdSetMode"));
    }
}
