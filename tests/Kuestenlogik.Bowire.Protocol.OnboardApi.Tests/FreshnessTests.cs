// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;
using Microsoft.Extensions.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>#19: a fresh stream starts with a current sample; the time a message was taken is read from its path.</summary>
public sealed class FreshnessTests
{
    private static readonly DateTimeOffset Subscribed = DateTimeOffset.UnixEpoch.AddSeconds(1_000);

    private static string Position(double seconds, int nanoseconds = 0)
        => string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $$"""{ "KeyId": "Drone_1", "PositionList": [ { "Timestamp": { "Seconds": {{seconds}}, "Nanoseconds": {{nanoseconds}} } } ] }""");

    private static OnboardApiFreshness Fresh(int toleranceMs = 0)
        => new(new OnboardApiFreshStream("ReportPositions", "PositionList[0].Timestamp", toleranceMs), Subscribed);

    [Theory]
    [InlineData("""{ "T": { "Seconds": 12, "Nanoseconds": 500000000 } }""", "T", 12.5)]
    [InlineData("""{ "T": [ 12, 250000000 ] }""", "T", 12.25)]
    [InlineData("""{ "T": 12 }""", "T", 12.0)]
    [InlineData("""{ "L": [ {}, { "T": 7 } ] }""", "L[1].T", 7.0)]
    [InlineData("""{ "T": "1970-01-01T00:00:12Z" }""", "T", 12.0)]
    [InlineData("""{ "KeyId": "drone1", "PositionList": [ { "Ellipsoidal": [ { "Latitude": 53.5 } ], "Timestamp": [ { "Seconds": 1766371200, "Nanoseconds": 250000000 } ] } ] }""",
        "PositionList[0].Timestamp[0]", 1766371200.25)]
    public void Taken_ReadsSecondsNanosecondsSecondsOrText(string frame, string path, double seconds)
        => Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(seconds), OnboardApiFreshness.Taken(frame, path));

    [Theory]
    [InlineData("""{ "T": 1 }""", "Missing")]
    [InlineData("""{ "L": [] }""", "L[0].T")]
    [InlineData("""{ "T": "soon" }""", "T")]
    [InlineData("""{ "T": {} }""", "T")]
    [InlineData("""not json""", "T")]
    public void Taken_WhatCannotBeRead_IsNull(string frame, string path)
        => Assert.Null(OnboardApiFreshness.Taken(frame, path));

    [Fact]
    public void Passes_AReplayedOldSample_IsLeftOut_TheFirstCurrentOneAndAllAfterPass()
    {
        var fresh = Fresh();

        Assert.False(fresh.Passes(Position(900)));
        Assert.True(fresh.Passes(Position(1_000, 1)));
        Assert.True(fresh.Passes(Position(900)));
    }

    [Fact]
    public void Passes_WithinTheTolerance_CountsAsCurrent()
    {
        var fresh = Fresh(toleranceMs: 500);

        Assert.False(fresh.Passes(Position(999, 400_000_000)));
        Assert.True(fresh.Passes(Position(999, 600_000_000)));
    }

    [Fact]
    public void Passes_AFrameWithoutAReadableTime_Passes()
        => Assert.True(Fresh().Passes("""{ "KeyId": "Drone_1" }"""));

    [Fact]
    public void Bind_FreshStreams_AreReadAndABadOneNamed()
    {
        const string E = "Bowire:Plugins:OnboardApi:Connections:0:Endpoints:1";
        var values = OptionsAndNoRuntimeTests.TwinValues();
        values[$"{E}:FreshStreams:0:Message"] = "ReportPositions";
        values[$"{E}:FreshStreams:0:TimestampPath"] = "PositionList[0].Timestamp";
        values[$"{E}:FreshStreams:0:ToleranceMs"] = "1000";
        values[$"{E}:FreshStreams:1:Message"] = "ReportAttitudes";
        values[$"{E}:FreshStreams:1:ToleranceMs"] = "soon";

        var options = OnboardApiOptions.Bind(OptionsAndNoRuntimeTests.Config(values).GetSection(OnboardApiOptions.SectionName));

        var camera = options.Connections[0].Endpoints[1];
        Assert.Equal([new OnboardApiFreshStream("ReportPositions", "PositionList[0].Timestamp", 1000)], camera.FreshStreams);
        Assert.Equal(camera.FreshStreams[0], camera.FreshStream("ReportPositions"));
        Assert.Null(camera.FreshStream("ReportAttitudes"));
        Assert.Contains(options.Problems, p => p.Contains($"{E}:FreshStreams:1", StringComparison.Ordinal));
    }
}
