// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using onboardapidotnet;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>The fake runtime's wire delivers between the two roles of an interface.</summary>
public sealed class FakeRuntimeTests
{
    private sealed class StickClient : M_FakeStick_IClient
    {
        public TaskCompletionSource<M_FakeStick_AxisType> Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void ReportAxis(M_FakeStick_AxisType Axis) => Received.TrySetResult(Axis);
    }

    private sealed class StickService : M_FakeStick_IService;

    [Fact]
    public async Task Loopback_DeliversAServiceReportToAClientCallback()
    {
        var name = Guid.NewGuid().ToString("N");
        var client = new StickClient();
        using var clientSide = M_FakeStick_Client.create(7, name, client);
        using var serviceSide = M_FakeStick_Service.create(7, name, new StickService());

        serviceSide.send().ReportAxis(new M_FakeStick_AxisType { KeyAxisIndex = 2, Value = 0.5 });
        var axis = await client.Received.Task.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, axis.KeyAxisIndex);
        Assert.Equal(0.5, axis.Value);
    }
}
