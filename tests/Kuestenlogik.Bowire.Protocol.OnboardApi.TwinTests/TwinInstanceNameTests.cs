// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests;

/// <summary>
/// #27, #18: the runtime refuses a second service of one name in a process, so only the
/// tests that fly the drone serve under the names the twin listens to. These run without
/// the runtime.
/// </summary>
public sealed class TwinInstanceNameTests
{
    private static IConfiguration Sample() => new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.twin.json")
        .Build();

    [Fact]
    public void ServedInstanceNames_TheSample_AreTheEndpointsBowireServes()
    {
        var served = Twin.ServedInstanceNames(Sample()).ToList();

        var (key, name) = Assert.Single(served);
        Assert.Equal("HidJoystick", name);
        Assert.Equal(name, Sample()[key]);
    }

    [Fact]
    public void OwnInstanceName_IsTheNameWithASuffixNoOtherCallGets()
    {
        var first = Twin.OwnInstanceName("HidJoystick");
        var second = Twin.OwnInstanceName("HidJoystick");

        Assert.StartsWith("HidJoystick-test-", first, StringComparison.Ordinal);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void TheTestsThatServeTheTwinsNames_TakeTurnsOnTheDrone()
    {
        Type[] pilots = [typeof(TwinFlightTests), typeof(TwinMissionTests), typeof(TwinReachabilityTests)];

        Assert.All(pilots, t => Assert.Equal(
            TheDrone.Name,
            t.GetCustomAttributes(typeof(CollectionAttribute), false).Cast<CollectionAttribute>().Single().Name));
    }
}
