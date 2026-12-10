// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;
using Microsoft.Extensions.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests;

/// <summary>
/// The user's runtime without the twin: a HidJoystick service and client in
/// this process, on <c>TwinTests:LoopbackDomainId</c>, over real DDS. What
/// the service reports reaches the client's callbacks, also after a garbage
/// collection.
/// </summary>
public sealed class RuntimeLoopbackTests
{
    [Fact]
    public async Task Runtime_ServiceReport_ReachesTheClient_AfterAGarbageCollection()
    {
        await using var twin = await Twin.OpenAsync(needsTwin: false);
        var settings = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("twinsettings.json").Build();
        var name = "bowire-loopback-" + Guid.NewGuid().ToString("N")[..8];
        var lab = new OnboardApiConnection("loopback", settings.GetValue<int>("TwinTests:LoopbackDomainId"), true, true,
            [
                new OnboardApiEndpointConfig("HidJoystick", name, OnboardApiRole.Service),
                new OnboardApiEndpointConfig("HidJoystick", name, OnboardApiRole.Client),
            ]);
        await using var endpoints = new OnboardApiEndpoints(OnboardApiCatalogue.Read(twin.Plugin.RuntimeAssembly!));
        var service = endpoints.Get(lab, lab.Endpoints[0]);
        var client = endpoints.Get(lab, lab.Endpoints[1]);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await using var frames = new Frames(ct => client.Subscribe("ReportAxis", ct), TestContext.Current.CancellationToken);
        await client.SubscriberCountReached("ReportAxis", 1).WaitAsync(TestContext.Current.CancellationToken);
        var args = OnboardApiMessageCodec.ToArguments(service.Sendable("ReportAxis")!, """{ "KeyAxisIndex": 3, "Value": 0.25, "IsRemoved": false }""");

        // DDS discovery between the two participants takes a moment; the
        // report is repeated until the client's first frame arrives — the
        // handshake — bounded by the configured deadline.
        using var deadline = new CancellationTokenSource(twin.Deadline);
        var first = frames.NextAsync(twin.Deadline);
        while (!first.IsCompleted)
        {
            deadline.Token.ThrowIfCancellationRequested();
            await service.SendAsync("ReportAxis", args);
            await Task.WhenAny(first, Task.Delay(TimeSpan.FromMilliseconds(200), deadline.Token).ContinueWith(_ => { }, TaskScheduler.Default));
        }
        var frame = await first;

        Assert.Equal(3u, frame.GetProperty("KeyAxisIndex").GetUInt32());
        Assert.Equal(0.25, frame.GetProperty("Value").GetDouble());
        TestContext.Current.TestOutputHelper?.WriteLine(frame.GetRawText());
    }
}
