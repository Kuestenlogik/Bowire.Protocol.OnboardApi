// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>
/// What a real runtime and the workbench form do that the first fake did
/// not: callbacks only the caller keeps alive, enums by name, empty strings
/// left out, NaN in telemetry, a create that fails once, a host that
/// disposes synchronously, and configuration typos.
/// </summary>
public sealed class ReviewFindingTests
{
    private const string Url = "onboardapi://lab";
    private readonly string _name = Guid.NewGuid().ToString("N");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The fake's state in the copy the plugin loaded (its own load context),
    /// not the project reference's copy: both have their own statics.
    /// </summary>
    private static object? State(string member, params object[] args)
    {
        var type = CatalogueTests.FakeCatalogue()[0].Messages[0].Parameters[0].Member.DeclaringType!.Assembly
            .GetType("onboardapidotnet.FakeRuntimeState", throwOnError: true)!;
        return args.Length == 0 && type.GetProperty(member) is { } property
            ? property.GetValue(null)
            : type.GetMethod(member)!.Invoke(null, args);
    }

    private static OnboardApiMessage Message(string iface, string name)
        => CatalogueTests.FakeCatalogue().Single(i => i.Name == iface).Messages.Single(m => m.Name == name);

    private OnboardApiConnection Lab(bool allowSend = true) => new("lab", 21, allowSend, TrustedNetwork: false,
        [
            new OnboardApiEndpointConfig("FakeStick", _name, OnboardApiRole.Service),
            new OnboardApiEndpointConfig("FakeStick", _name, OnboardApiRole.Client),
        ]);

    private BowireOnboardApiProtocol Plugin(bool allowSend)
    {
        var values = new Dictionary<string, string?>
        {
            ["Bowire:Plugins:OnboardApi:RuntimePath"] = RuntimeLoaderTests.FakeFolder,
            ["Bowire:Plugins:OnboardApi:Connections:0:Name"] = "lab",
            ["Bowire:Plugins:OnboardApi:Connections:0:DomainId"] = "22",
            ["Bowire:Plugins:OnboardApi:Connections:0:AllowSend"] = allowSend ? "true" : "false",
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:Interface"] = "FakeStick",
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:InstanceName"] = _name,
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:Role"] = "Service",
        };
        var plugin = new BowireOnboardApiProtocol();
        plugin.Initialize(new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build())
            .BuildServiceProvider());
        return plugin;
    }

    private const string Axis = """{ "Axis": { "KeyAxisIndex": 1, "Value": 0.5 } }""";

    // C1: the runtime does not keep the callbacks alive; the endpoint must.
    [Fact]
    public async Task Callbacks_SurviveAGarbageCollection()
    {
        await using var endpoints = new OnboardApiEndpoints(CatalogueTests.FakeCatalogue());
        var lab = Lab();
        var client = endpoints.Get(lab, lab.Endpoints[1]);
        var service = endpoints.Get(lab, lab.Endpoints[0]);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var lost = (int)State("LostCallbacks")!;

        await service.SendAsync("ReportAxis", OnboardApiMessageCodec.ToArguments(service.Sendable("ReportAxis")!, Axis));

        Assert.Equal(lost, (int)State("LostCallbacks")!);
        GC.KeepAlive(client);
    }

    // C2: the form sends an enum by name, and leaves the first value out.
    [Fact]
    public void ToArguments_AnEnumByName_IsThatValue()
    {
        var args = OnboardApiMessageCodec.ToArguments(Message("FakeCamera", "CmdSetMode"), """{ "Mode": "Night", "Label": "dusk" }""");

        Assert.Equal("Night", args[0]!.ToString());
    }

    [Fact]
    public void ToArguments_AnEnumLeftOut_IsTheFirstDeclaredValue()
    {
        var args = OnboardApiMessageCodec.ToArguments(Message("FakeCamera", "CmdSetMode"), "{}");

        Assert.Equal("Day", args[0]!.ToString());
    }

    [Fact]
    public void ToJson_AnEnum_IsItsName()
    {
        var message = Message("FakeCamera", "CmdSetMode");

        var night = Enum.Parse(message.Parameters[0].ParameterType, "Night");

        using var doc = JsonDocument.Parse(OnboardApiMessageCodec.ToJson(message, [night, "dusk"]));

        Assert.Equal("Night", doc.RootElement.GetProperty("Mode").GetString());
    }

    // C3: the form leaves an empty string out; the runtime refuses null.
    [Fact]
    public void ToArguments_AStringLeftOut_IsEmpty()
    {
        var args = OnboardApiMessageCodec.ToArguments(Message("FakeCamera", "CmdSetMode"), """{ "Mode": "Day" }""");

        Assert.Equal("", args[1]);
    }

    // I6: telemetry reports "unknown" as NaN; the frame must still arrive.
    [Fact]
    public void ToJson_NaN_IsWritten()
    {
        var message = Message("FakeMount", "ReportAxisRotations");
        var args = OnboardApiMessageCodec.ToArguments(message, """{ "AxisRotations": [ { "AxisId": "Yaw", "Angle": [ "NaN" ] } ] }""");

        var json = OnboardApiMessageCodec.ToJson(message, args);

        Assert.Contains("NaN", json, StringComparison.Ordinal);
    }

    // I1: a refused send never reaches the runtime, not even its create.
    [Fact]
    public async Task Invoke_Refused_CreatesNoEndpoint()
    {
        await using var off = Plugin(allowSend: false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => off.InvokeAsync(Url, "FakeStick", "ReportAxis", [Axis], false, null, Ct));
        await using var on = Plugin(allowSend: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => on.InvokeAsync(Url, "FakeStick", "CmdCalibrate", ["{}"], false, null, Ct));

        Assert.Equal(0, (int)State("CreatedCount", _name)!);
    }

    // I2: the host disposes plugins synchronously, on restart and unload.
    [Fact]
    public async Task Dispose_AsTheHostDoes_LeavesTheDomain()
    {
        var plugin = Plugin(allowSend: true);
        await plugin.InvokeAsync(Url, "FakeStick", "ReportAxis", [Axis], false, null, Ct);
        Assert.Equal(1, (int)State("Members", _name)!);

        ((IDisposable)plugin).Dispose();

        Assert.Equal(0, (int)State("Members", _name)!);
    }

    // I3: a create that failed once (network not up yet) is tried again.
    [Fact]
    public async Task Get_ACreateThatFailedOnce_IsTriedAgain()
    {
        await using var endpoints = new OnboardApiEndpoints(CatalogueTests.FakeCatalogue());
        var lab = Lab();
        State("FailNextCreate", _name);

        Assert.Throws<InvalidOperationException>(() => endpoints.Get(lab, lab.Endpoints[0]));

        Assert.NotNull(endpoints.Get(lab, lab.Endpoints[0]));
    }

    // I4: a typo never silently becomes domain 0 or the client role.
    [Theory]
    [InlineData("DomainId", "2 x", "Connections:0:DomainId")]
    [InlineData("Endpoints:0:Role", "Sevice", "Connections:0:Endpoints:0:Role")]
    public void Bind_AnUnreadableSetting_IsLeftOutAndNamed(string key, string value, string named)
    {
        var values = new Dictionary<string, string?>
        {
            ["Bowire:Plugins:OnboardApi:Connections:0:Name"] = "lab",
            ["Bowire:Plugins:OnboardApi:Connections:0:DomainId"] = "2",
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:Interface"] = "FakeStick",
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:InstanceName"] = "s",
            ["Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:Role"] = "Service",
        };
        values["Bowire:Plugins:OnboardApi:Connections:0:" + key] = value;
        var section = new ConfigurationBuilder().AddInMemoryCollection(values).Build().GetSection(OnboardApiOptions.SectionName);

        var options = OnboardApiOptions.Bind(section);

        Assert.True(options.Connections.Count == 0 || options.Connections[0].Endpoints.Count == 0);
        Assert.Contains(options.Problems, p => p.Contains("Bowire:Plugins:OnboardApi:" + named, StringComparison.Ordinal));
    }
}
