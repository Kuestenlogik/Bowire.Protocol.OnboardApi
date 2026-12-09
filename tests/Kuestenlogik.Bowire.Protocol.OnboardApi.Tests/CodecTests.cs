// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>A form's JSON becomes the message's typed parameters, and back.</summary>
public sealed class CodecTests
{
    private static OnboardApiMessage Message(string iface, string name)
        => CatalogueTests.FakeCatalogue().Single(i => i.Name == iface).Messages.Single(m => m.Name == name);

    private static object? Prop(object? target, string name) => target!.GetType().GetProperty(name)!.GetValue(target);

    [Fact]
    public void ToArguments_ReportAxis_BuildsTheAxisType()
    {
        var args = OnboardApiMessageCodec.ToArguments(Message("FakeStick", "ReportAxis"), """{ "Axis": { "KeyAxisIndex": 2, "Value": 0.5 } }""");

        var axis = Assert.Single(args);
        Assert.Equal("M_FakeStick_AxisType", axis!.GetType().Name);
        Assert.Equal(2, Prop(axis, "KeyAxisIndex"));
        Assert.Equal(0.5, Prop(axis, "Value"));
    }

    [Fact]
    public void ToArguments_AStringWhereANumberBelongs_NamesTheField()
    {
        var refused = Assert.Throws<ArgumentException>(() => OnboardApiMessageCodec.ToArguments(
            Message("FakeStick", "ReportAxis"), """{ "Axis": { "KeyAxisIndex": 1, "Value": "high" } }"""));

        Assert.Contains("Axis.Value", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToArguments_AnUnknownProperty_IsRefusedByName()
    {
        var refused = Assert.Throws<ArgumentException>(() => OnboardApiMessageCodec.ToArguments(
            Message("FakeStick", "ReportAxis"), """{ "Bogus": 1 }"""));

        Assert.Contains("Bogus", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToArguments_AnUnknownNestedProperty_IsRefusedByPath()
    {
        var refused = Assert.Throws<ArgumentException>(() => OnboardApiMessageCodec.ToArguments(
            Message("FakeStick", "ReportAxis"), """{ "Axis": { "Speed": 1 } }"""));

        Assert.Contains("Axis.Speed", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToArguments_NotAnObject_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => OnboardApiMessageCodec.ToArguments(Message("FakeStick", "ReportAxis"), "[1]"));
        Assert.Throws<ArgumentException>(() => OnboardApiMessageCodec.ToArguments(Message("FakeStick", "ReportAxis"), "{ not json"));
    }

    [Fact]
    public void RoundTrip_ReportZoomLevel_KeepsIsRemoved()
    {
        var message = Message("FakeCamera", "ReportZoomLevel");
        var args = OnboardApiMessageCodec.ToArguments(message, """{ "Level": { "Level": 3 }, "IsRemoved": true }""");

        var json = OnboardApiMessageCodec.ToJson(message, args);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(3, doc.RootElement.GetProperty("Level").GetProperty("Level").GetInt32());
        Assert.True(doc.RootElement.GetProperty("IsRemoved").GetBoolean());
    }

    // The runtime's lists are classes implementing IList<T>, not arrays.
    [Fact]
    public void RoundTrip_NotifyAxisRotations_FillsTheRuntimesListTypes()
    {
        var message = Message("FakeMount", "NotifyAxisRotations");
        var args = OnboardApiMessageCodec.ToArguments(message,
            """{ "InputSourceClientId": "bowire", "AxisRotations": [ { "AxisId": "Yaw", "Angle": [ 10.5 ] } ] }""");

        Assert.Equal("M_FakeChain_AxisRotationListType", args[1]!.GetType().Name);
        using var doc = JsonDocument.Parse(OnboardApiMessageCodec.ToJson(message, args));
        var rotation = doc.RootElement.GetProperty("AxisRotations")[0];
        Assert.Equal("Yaw", rotation.GetProperty("AxisId").GetString());
        Assert.Equal(10.5, rotation.GetProperty("Angle")[0].GetDouble());
    }
}
