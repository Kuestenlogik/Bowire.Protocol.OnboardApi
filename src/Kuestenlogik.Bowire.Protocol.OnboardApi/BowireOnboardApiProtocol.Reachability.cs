// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using Kuestenlogik.Bowire.Models;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;
using Microsoft.Extensions.Logging;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi;

/// <summary>Bowire#1215: whether the twin and its interfaces are there, from DDS discovery.</summary>
public sealed partial class BowireOnboardApiProtocol : IBowireReachability
{
    private TimeProvider _time = TimeProvider.System;

    /// <summary>The runtime's discovery, or <c>null</c>; tests put a fake in.</summary>
    internal IOnboardApiDiscovery? Discovery { get; set; }

    /// <inheritdoc />
    public Task<BowireReachability> GetReachabilityAsync(string serverUrl, IReadOnlyList<string> services, CancellationToken ct)
        => Task.FromResult(Look(serverUrl, services));

    /// <inheritdoc />
    /// <remarks>
    /// Without <c>ReachabilityIntervalMs</c> on the connection: one look. With
    /// it: a look at that interval, reported when it differs from the last.
    /// </remarks>
    public async IAsyncEnumerable<BowireReachability> WatchReachabilityAsync(string serverUrl, IReadOnlyList<string> services,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var interval = ConnectionFor(serverUrl)?.ReachabilityIntervalMs ?? 0;
        if (interval <= 0)
        {
            yield return Look(serverUrl, services);
            yield break;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(interval), _time);
        await foreach (var change in OnboardApiReachability.Watch(() => Look(serverUrl, services), timer.WaitForNextTickAsync, ct)
            .ConfigureAwait(false))
        {
            yield return change;
        }
    }

    private BowireReachability Look(string serverUrl, IReadOnlyList<string> services)
        => OnboardApiReachability.Look(ConnectionFor(serverUrl), serverUrl, _endpoints is null ? Status ?? "The onboardapi runtime is not loaded." : null,
            Discovery, services, _time.GetUtcNow());

    /// <summary>Opens discovery on every configured domain, so it has seen the domain by the time it is asked.</summary>
    private void OpenDiscovery(System.Reflection.Assembly runtime)
    {
        Discovery = OnboardApiRuntimeDiscovery.TryCreate(runtime, _time);
        if (Discovery is null)
        {
            LogNoDiscovery(_logger);
            return;
        }
        foreach (var domain in _options.Connections.Select(c => c.DomainId).Distinct())
        {
            try
            {
                Discovery.OpenedAt(domain);
            }
#pragma warning disable CA1031 // Do not catch general exception types — a domain discovery cannot open must not keep the plugin from loading.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogDiscoveryFailed(_logger, domain, ex.Message);
            }
        }
    }

    [LoggerMessage(EventId = 4103, Level = LogLevel.Warning,
        Message = "onboardapi runtime offers no DDS discovery: the control panel cannot tell whether the target is there")]
    private static partial void LogNoDiscovery(ILogger logger);

    [LoggerMessage(EventId = 4104, Level = LogLevel.Warning, Message = "onboardapi DDS discovery on domain {DomainId} did not open: {Problem}")]
    private static partial void LogDiscoveryFailed(ILogger logger, int domainId, string problem);
}
