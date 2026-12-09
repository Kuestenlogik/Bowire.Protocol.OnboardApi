// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>
/// The plugin's configuration comes from <c>Bowire:Plugins:OnboardApi</c>;
/// without a runtime it offers nothing and says which setting is missing.
/// </summary>
public sealed class OptionsAndNoRuntimeTests
{
    internal static IConfiguration Config(IDictionary<string, string?> values)
        => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    internal static Dictionary<string, string?> TwinValues(string? runtimePath = null) => new()
    {
        ["Bowire:Plugins:OnboardApi:RuntimePath"] = runtimePath,
        ["Bowire:Plugins:OnboardApi:Connections:0:Name"] = "twin",
        ["Bowire:Plugins:OnboardApi:Connections:0:DomainId"] = "2",
        ["Bowire:Plugins:OnboardApi:Connections:0:AllowSend"] = "true",
        ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:Interface"] = "HidJoystick",
        ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:InstanceName"] = "Bowire",
        ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:Role"] = "Service",
        ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:1:Interface"] = "Camera",
        ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:1:InstanceName"] = "Bowire",
        ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:1:Role"] = "Client",
    };

    internal static BowireOnboardApiProtocol Plugin(IConfiguration config)
    {
        var plugin = new BowireOnboardApiProtocol();
        plugin.Initialize(new ServiceCollection().AddSingleton(config).BuildServiceProvider());
        return plugin;
    }

    [Fact]
    public void Bind_ReadsConnectionsEndpointsAndRoles()
    {
        var options = OnboardApiOptions.Bind(Config(TwinValues()).GetSection(OnboardApiOptions.SectionName));

        var twin = Assert.Single(options.Connections);
        Assert.Equal("twin", twin.Name);
        Assert.Equal(2, twin.DomainId);
        Assert.True(twin.AllowSend);
        Assert.False(twin.TrustedNetwork);
        Assert.Equal(
            [
                new OnboardApiEndpointConfig("HidJoystick", "Bowire", OnboardApiRole.Service),
                new OnboardApiEndpointConfig("Camera", "Bowire", OnboardApiRole.Client),
            ],
            twin.Endpoints);
    }

    [Fact]
    public async Task Discover_WithoutARuntimePath_ReturnsNoServicesAndSaysWhatIsMissing()
    {
        await using var plugin = Plugin(Config(TwinValues()));

        var services = await plugin.DiscoverAsync("onboardapi://twin", false, TestContext.Current.CancellationToken);

        Assert.Empty(services);
        Assert.Contains("Bowire:Plugins:OnboardApi:RuntimePath", plugin.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Discover_ForAnotherScheme_ReturnsNothing()
    {
        await using var plugin = Plugin(Config(TwinValues()));

        var services = await plugin.DiscoverAsync("http://localhost:5000", false, TestContext.Current.CancellationToken);

        Assert.Empty(services);
    }
}
