// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>Sending over DDS on a segment nobody vouched for is flagged.</summary>
public sealed class SecurityCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyList<BowireSecurityCheckResult>> Check(bool allowSend, bool trusted, string target = "onboardapi://lab")
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bowire:Plugins:OnboardApi:Connections:0:Name"] = "lab",
            ["Bowire:Plugins:OnboardApi:Connections:0:DomainId"] = "2",
            ["Bowire:Plugins:OnboardApi:Connections:0:AllowSend"] = allowSend ? "true" : "false",
            ["Bowire:Plugins:OnboardApi:Connections:0:TrustedNetwork"] = trusted ? "true" : "false",
        }).Build();
        await using var plugin = new BowireOnboardApiProtocol();
        plugin.Initialize(new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider());
        return await plugin.RunSecurityChecksAsync(new BowireSecurityCheckContext(target), Ct);
    }

    [Fact]
    public async Task SendOnUntrusted_IsCritical()
    {
        var result = Assert.Single(await Check(allowSend: true, trusted: false));

        Assert.Equal("ONBOARDAPI-SEND-UNTRUSTED", result.Id);
        Assert.Equal("Sending to onboardapi devices on an untrusted network", result.Title);
        Assert.Equal("API8:2023", result.OwaspApi);
        Assert.Equal(BowireSecurityCheckStatus.Vulnerable, result.Status);
        Assert.Equal("critical", result.Severity);
        Assert.Contains("'lab'", result.Detail, StringComparison.Ordinal);
        Assert.Contains("domain 2", result.Detail, StringComparison.Ordinal);
        Assert.Contains("no authentication", result.Detail, StringComparison.Ordinal);
        Assert.Contains("TrustedNetwork", result.Remediation, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendOff_IsSafe()
        => Assert.Equal(BowireSecurityCheckStatus.Safe, Assert.Single(await Check(allowSend: false, trusted: false)).Status);

    [Fact]
    public async Task SendOnTrusted_IsSafe()
        => Assert.Equal(BowireSecurityCheckStatus.Safe, Assert.Single(await Check(allowSend: true, trusted: true)).Status);

    [Fact]
    public async Task OtherTarget_AnswersNothing()
    {
        Assert.Empty(await Check(allowSend: true, trusted: false, target: "https://api.example.test"));
        Assert.Empty(await Check(allowSend: true, trusted: false, target: "onboardapi://elsewhere"));
    }
}
