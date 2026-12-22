// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Models;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests;

/// <summary>Bowire#1215 on the real runtime: DDS discovery sees the running twin.</summary>
[Collection(TheDrone.Name)]
public sealed class TwinReachabilityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reachability_TheTwinRuns_ItsInterfacesAreThere()
    {
        await using var twin = await Twin.OpenAsync(flies: true);
        string[] services = ["HidJoystick", "Camera"];

        // The watch looks at the sample's interval and reports changes: wait for the twin to be seen.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(twin.Deadline);
        BowireReachability? seen = null;
        try
        {
            await foreach (var r in twin.Plugin.WatchReachabilityAsync(Twin.Url, services, deadline.Token))
            {
                seen = r;
                if (r.Services.All(s => s.State == BowireReachabilityState.Reachable)) break;
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            // The deadline passed; the last look says why below.
        }

        Assert.NotNull(seen);
        Assert.Equal(BowireReachabilityState.Reachable, seen.Target);
        Assert.All(seen.Services, s => Assert.True(s.State == BowireReachabilityState.Reachable, $"{s.Service}: {s.State} {s.Reason}"));
    }
}
