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
    private static OnboardApiMessage Odd()
    {
        var send = typeof(OddSender).GetMethod(nameof(OddSender.ReportOdd))!;
        return new OnboardApiMessage("ReportOdd", OnboardApiDirection.ToClient, send.GetParameters(), false, send, null);
    }

    /// <summary>#10: the workbench form's spelling of a name with underscores is taken, at every depth.</summary>
    [Fact]
    public void ToArguments_TheFormsSpellingOfNamesWithUnderscores_IsTaken()
    {
        var args = OnboardApiMessageCodec.ToArguments(Odd(), """{ "OddValue": { "KeyAxis": 3, "Items": [ { "Key_axis": 4 }, { "KeyAxis": 5 } ] }, "PlainCount": 2 }""");

        var odd = Assert.IsType<OddType>(args[0]);
        Assert.Equal(3, odd.Key_axis);
        Assert.Equivalent(new[] { new OddItem { Key_axis = 4 }, new OddItem { Key_axis = 5 } }, odd.Items);
        Assert.Equal(2, args[1]);
    }

    [Fact]
    public void ToArguments_TheRuntimesOwnSpelling_StillWorks()
    {
        var args = OnboardApiMessageCodec.ToArguments(Odd(), """{ "Odd_value": { "Key_axis": 3 }, "Plain_count": 2 }""");

        Assert.Equivalent(new OddType { Key_axis = 3 }, args[0]);
        Assert.Equal(2, args[1]);
    }

    [Theory]
    [InlineData("Key_axis", "KeyAxis")]
    [InlineData("Plain", "Plain")]
    [InlineData("a_b_c", "aBC")]
    [InlineData("Upper_Case", "Upper_Case")]
    public void CamelCased_IsTheFormsSpelling(string name, string spelled)
        => Assert.Equal(spelled, OnboardApiMessageCodec.CamelCased(name));

    /// <summary>#10: an explicit null is refused by name, so a channel answers sendRejected.</summary>
    [Fact]
    public void ToArguments_AnExplicitNull_IsRefusedNamingTheParameter()
    {
        var refused = Assert.Throws<ArgumentException>(() => OnboardApiMessageCodec.ToArguments(Odd(), """{ "Odd_value": null }"""));

        Assert.Contains("Odd_value", refused.Message, StringComparison.Ordinal);
        Assert.Contains("null", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>#10: what a runtime property setter throws is bad input for that parameter.</summary>
    [Fact]
    public void ToArguments_ASetterThatThrows_IsAnArgumentExceptionNamingTheParameter()
    {
        var refused = Assert.Throws<ArgumentException>(() => OnboardApiMessageCodec.ToArguments(Odd(), """{ "Odd_value": { "Guarded": -1 } }"""));

        Assert.Contains("Odd_value", refused.Message, StringComparison.Ordinal);
        Assert.Contains("negative", refused.Message, StringComparison.Ordinal);
    }

    internal static class OddSender
    {
        public static void ReportOdd(OddType Odd_value, int Plain_count) { _ = (Odd_value, Plain_count); }
    }

    internal sealed class OddType
    {
        private int _guarded;

        public int Key_axis { get; set; }

        public List<OddItem> Items { get; set; } = [];

        public int Guarded
        {
            get => _guarded;
            set => _guarded = value >= 0 ? value : throw new InvalidOperationException("Guarded cannot be negative.");
        }
    }

    internal sealed class OddItem
    {
        public int Key_axis { get; set; }
    }
}
