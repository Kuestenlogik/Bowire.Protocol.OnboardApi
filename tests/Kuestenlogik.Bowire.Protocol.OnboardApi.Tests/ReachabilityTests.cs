// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Models;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>
/// Bowire#1215: whether the twin and its interfaces are there, from DDS
/// discovery: an endpoint is there when its counterpart with the same instance
/// name is.
/// </summary>
public sealed class ReachabilityTests : IDisposable
{
    private const string Url = "onboardapi://lab";
    private readonly string _name = Guid.NewGuid().ToString("N");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A discovery the test fills: (interface, services?) → instance names.</summary>
    private sealed class FakeDiscovery(DateTimeOffset openedAt) : IOnboardApiDiscovery
    {
        public Dictionary<(string Interface, bool Services), List<string>> Seen { get; } = [];
        public Exception? Fails { get; set; }

        public IReadOnlyList<OnboardApiPeer> Find(int domainId, string interfaceName, bool services)
        {
            if (Fails is { } ex) throw ex;
            return Seen.TryGetValue((interfaceName, services), out var names)
                ? [.. names.Select(n => new OnboardApiPeer(n, "Game", 1, "twin"))]
                : [];
        }

        public DateTimeOffset OpenedAt(int domainId) => openedAt;

        public void Dispose() { }
    }

    private OnboardApiConnection Lab(int settleMs = 0) => new("lab", 2, AllowSend: true, TrustedNetwork: false,
        [
            new OnboardApiEndpointConfig("FakeStick", _name, OnboardApiRole.Service),
            new OnboardApiEndpointConfig("FakeCamera", _name, OnboardApiRole.Client),
        ])
    { DiscoverySettleMs = settleMs };

    private static readonly DateTimeOffset Opened = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A discovery that sees nothing.</summary>
    private readonly FakeDiscovery _nothing = new(Opened);

    public void Dispose() => _nothing.Dispose();

    private static BowireServiceReachability Of(BowireReachability r, string service) => r.Services.Single(s => s.Service == service);

    [Fact]
    public void Look_TheCounterpartsAreThere_IsReachable()
    {
        using var discovery = new FakeDiscovery(Opened);
        discovery.Seen[("FakeStick", false)] = [_name];   // a client of the stick Bowire serves
        discovery.Seen[("FakeCamera", true)] = [_name];   // the camera service Bowire is a client of

        var r = OnboardApiReachability.Look(Lab(), Url, null, discovery, ["FakeStick", "FakeCamera"], Opened.AddSeconds(5));

        Assert.Equal(BowireReachabilityState.Reachable, r.Target);
        Assert.All(r.Services, s => Assert.Equal(BowireReachabilityState.Reachable, s.State));
    }

    [Fact]
    public void Look_NothingThere_IsUnreachable_AndSaysWhatIsMissing()
    {
        var r = OnboardApiReachability.Look(Lab(), Url, null, _nothing, ["FakeStick", "FakeCamera"], Opened.AddSeconds(5));

        Assert.Equal(BowireReachabilityState.Unreachable, r.Target);
        Assert.Contains("DDS domain 2", r.Reason, StringComparison.Ordinal);
        Assert.Equal($"No client of FakeStick '{_name}' on DDS domain 2.", Of(r, "FakeStick").Reason);
        Assert.Equal($"No service of FakeCamera '{_name}' on DDS domain 2.", Of(r, "FakeCamera").Reason);
    }

    [Fact]
    public void Look_OneInterfaceThere_TheTargetIsReachable_TheOtherIsNot()
    {
        using var discovery = new FakeDiscovery(Opened);
        discovery.Seen[("FakeStick", false)] = [_name];

        var r = OnboardApiReachability.Look(Lab(), Url, null, discovery, ["FakeStick", "FakeCamera"], Opened.AddSeconds(5));

        Assert.Equal(BowireReachabilityState.Reachable, r.Target);
        Assert.Equal(BowireReachabilityState.Reachable, Of(r, "FakeStick").State);
        Assert.Equal(BowireReachabilityState.Unreachable, Of(r, "FakeCamera").State);
    }

    [Fact]
    public void Look_ACounterpartWithAnotherInstanceName_DoesNotCount()
    {
        using var discovery = new FakeDiscovery(Opened);
        discovery.Seen[("FakeStick", false)] = ["someone-else"];
        discovery.Seen[("FakeStick", true)] = [_name];    // the same role as Bowire's: not a counterpart

        var r = OnboardApiReachability.Look(Lab(), Url, null, discovery, ["FakeStick"], Opened.AddSeconds(5));

        Assert.Equal(BowireReachabilityState.Unreachable, Of(r, "FakeStick").State);
    }

    [Fact]
    public void Look_WhileDiscoverySettles_NothingFoundIsUnknown()
    {
        var r = OnboardApiReachability.Look(Lab(settleMs: 3000), Url, null, _nothing, ["FakeStick"], Opened.AddSeconds(1));

        Assert.Equal(BowireReachabilityState.Unknown, r.Target);
        Assert.Equal(BowireReachabilityState.Unknown, Of(r, "FakeStick").State);
        Assert.Contains("still starting", r.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Look_AServiceTheConnectionDoesNotHave_IsUnknown()
    {
        var r = OnboardApiReachability.Look(Lab(), Url, null, _nothing, ["Gimbal"], Opened.AddSeconds(5));

        Assert.Equal(BowireReachabilityState.Unknown, Of(r, "Gimbal").State);
    }

    [Fact]
    public void Look_NoRuntime_NoConnection_NoDiscovery()
    {
        var noRuntime = OnboardApiReachability.Look(Lab(), Url, "No onboardapi runtime configured.", null, ["FakeStick"], Opened);
        var noConnection = OnboardApiReachability.Look(null, "onboardapi://nowhere", null, _nothing, ["FakeStick"], Opened);
        var noDiscovery = OnboardApiReachability.Look(Lab(), Url, null, null, ["FakeStick"], Opened);

        Assert.Equal((BowireReachabilityState.Unreachable, "No onboardapi runtime configured."), (noRuntime.Target, noRuntime.Reason));
        Assert.Equal(BowireReachabilityState.Unreachable, Of(noRuntime, "FakeStick").State);
        Assert.Equal(BowireReachabilityState.Unreachable, noConnection.Target);
        Assert.Contains("onboardapi://nowhere", noConnection.Reason, StringComparison.Ordinal);
        Assert.Equal(BowireReachabilityState.Unknown, noDiscovery.Target);
    }

    // ---- the runtime's discovery, through the fake runtime's ddkit types ----

    private static System.Reflection.Assembly FakeRuntime() => OnboardApiRuntimeLoader.TryLoad(RuntimeLoaderTests.FakeFolder, out _)!.Assembly;

    private static IDisposable Announce(System.Reflection.Assembly runtime, int domain, string iface, string name, bool isService)
        => (IDisposable)runtime.GetType("onboardapidotnet.FakeRuntimeState", throwOnError: true)!
            .GetMethod("Announce")!.Invoke(null, [domain, iface, name, isService])!;

    [Fact]
    public void RuntimeDiscovery_FindsWhatIsAnnounced_ByRole_AndForgetsWhatLeft()
    {
        var runtime = FakeRuntime();
        using var discovery = OnboardApiRuntimeDiscovery.TryCreate(runtime, TimeProvider.System)!;
        var client = Announce(runtime, 31, "FakeStick", _name, isService: false);

        Assert.Contains(discovery.Find(31, "FakeStick", services: false), p => p.InstanceName == _name);
        Assert.DoesNotContain(discovery.Find(31, "FakeStick", services: true), p => p.InstanceName == _name);
        client.Dispose();
        Assert.DoesNotContain(discovery.Find(31, "FakeStick", services: false), p => p.InstanceName == _name);
    }

    [Fact]
    public void RuntimeDiscovery_ARuntimeWithoutIt_IsNone()
        => Assert.Null(OnboardApiRuntimeDiscovery.TryCreate(typeof(ReachabilityTests).Assembly, TimeProvider.System));

    // ---- the plugin: one look, or a watch at the configured interval ----

    private (BowireOnboardApiProtocol Plugin, FakeTimeProvider Time) Plugin(string? intervalMs)
    {
        var time = new FakeTimeProvider(Opened);
        var values = new Dictionary<string, string?>
        {
            ["Bowire:Plugins:OnboardApi:RuntimePath"] = RuntimeLoaderTests.FakeFolder,
            ["Bowire:Plugins:OnboardApi:Connections:0:Name"] = "lab",
            ["Bowire:Plugins:OnboardApi:Connections:0:DomainId"] = "2",
            ["Bowire:Plugins:OnboardApi:Connections:0:ReachabilityIntervalMs"] = intervalMs,
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:Interface"] = "FakeStick",
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:InstanceName"] = _name,
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:Role"] = "Service",
        };
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build())
            .AddSingleton<TimeProvider>(time)
            .BuildServiceProvider();
        var plugin = new BowireOnboardApiProtocol();
        plugin.Initialize(services);
        return (plugin, time);
    }

    [Fact]
    public async Task Plugin_TheRuntimeLoaded_OpensDiscovery_AndAnswersFromIt()
    {
        var (plugin, _) = Plugin(null);
        await using var _plugin = plugin;

        var r = await plugin.GetReachabilityAsync(Url, ["FakeStick"], Ct);

        Assert.NotNull(plugin.Discovery);
        Assert.Equal(BowireReachabilityState.Unreachable, r.Target);
    }

    [Fact]
    public async Task Watch_WithoutAnInterval_LooksOnce()
    {
        var (plugin, _) = Plugin(null);
        await using var _plugin = plugin;

        var seen = new List<BowireReachability>();
        await foreach (var r in plugin.WatchReachabilityAsync(Url, ["FakeStick"], Ct)) seen.Add(r);

        Assert.Single(seen);
    }

    [Fact]
    public async Task Watch_ReportsTheFirstLook_ThenOnlyChanges()
    {
        // Each tick is a look; the test's ticks end the watch, so a wrong look fails instead of waiting.
        using var discovery = new FakeDiscovery(Opened);
        var lab = Lab();
        var looks = 0;
        BowireReachability Look()
        {
            looks++;
            if (looks == 3) discovery.Seen[("FakeStick", false)] = [_name];   // the twin's client arrives
            return OnboardApiReachability.Look(lab, Url, null, discovery, ["FakeStick"], Opened.AddSeconds(5));
        }
        var ticks = 3;

        var seen = new List<BowireReachabilityState>();
        await foreach (var r in OnboardApiReachability.Watch(Look, _ => ValueTask.FromResult(ticks-- > 0), Ct)) seen.Add(r.Target);

        Assert.Equal(4, looks);
        Assert.Equal([BowireReachabilityState.Unreachable, BowireReachabilityState.Reachable], seen);
    }

    [Fact]
    public async Task Watch_WithAnInterval_LooksAgainAtEachTick()
    {
        var (plugin, time) = Plugin("500");
        await using var _plugin = plugin;
        using var discovery = new FakeDiscovery(Opened);
        plugin.Discovery = discovery;
        discovery.Seen[("FakeStick", false)] = [_name];

        await using var watch = plugin.WatchReachabilityAsync(Url, ["FakeStick"], Ct).GetAsyncEnumerator(Ct);
        Assert.True(await watch.MoveNextAsync());
        Assert.Equal(BowireReachabilityState.Reachable, watch.Current.Target);
        var next = watch.MoveNextAsync();                        // the watch waits at its timer now
        discovery.Seen.Clear();                                  // the twin is gone
        time.Advance(TimeSpan.FromMilliseconds(500));

        Assert.True(await next);
        Assert.Equal(BowireReachabilityState.Unreachable, watch.Current.Target);
    }

    [Fact]
    public void Options_AMillisecondSettingThatIsNoNumber_IsAProblem_AndReadsZero()
    {
        var section = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bowire:Plugins:OnboardApi:Connections:0:Name"] = "lab",
            ["Bowire:Plugins:OnboardApi:Connections:0:DomainId"] = "2",
            ["Bowire:Plugins:OnboardApi:Connections:0:ReachabilityIntervalMs"] = "soon",
            ["Bowire:Plugins:OnboardApi:Connections:0:DiscoverySettleMs"] = "3000",
        }).Build().GetSection(OnboardApiOptions.SectionName);

        var options = OnboardApiOptions.Bind(section);

        var lab = Assert.Single(options.Connections);
        Assert.Equal((0, 3000), (lab.ReachabilityIntervalMs, lab.DiscoverySettleMs));
        Assert.Contains(options.Problems, p => p.Contains("ReachabilityIntervalMs", StringComparison.Ordinal));
    }
}
