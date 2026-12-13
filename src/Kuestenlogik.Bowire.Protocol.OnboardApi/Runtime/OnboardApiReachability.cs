// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Models;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>
/// Whether a connection's target and its interfaces are there (Bowire#1215),
/// from DDS discovery: an endpoint is there when its counterpart is — the
/// clients of an interface Bowire serves, the service of one Bowire is a
/// client of — with the same instance name.
/// </summary>
internal static class OnboardApiReachability
{
    /// <summary>One look.</summary>
    /// <param name="connection">The connection the server URL names, or <c>null</c>.</param>
    /// <param name="serverUrl">The server URL asked about, for the reason.</param>
    /// <param name="notReady">Why the plugin offers nothing (no runtime), or <c>null</c>.</param>
    /// <param name="discovery">The runtime's discovery, or <c>null</c> when it has none.</param>
    /// <param name="services">The workbench services asked about.</param>
    /// <param name="now">The time, for the discovery's settling.</param>
    public static BowireReachability Look(OnboardApiConnection? connection, string serverUrl, string? notReady,
        IOnboardApiDiscovery? discovery, IReadOnlyList<string> services, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (notReady is not null) return Unreachable(services, notReady);
        if (connection is null) return Unreachable(services, $"No onboardapi connection is configured for '{serverUrl}'.");
        if (discovery is null) return BowireReachability.Unknown(services, "This onboardapi runtime offers no DDS discovery.");

        var domain = connection.DomainId;
        var settling = now - discovery.OpenedAt(domain) < TimeSpan.FromMilliseconds(connection.DiscoverySettleMs);
        var starting = $"DDS discovery on domain {domain} is still starting.";
        var present = connection.Endpoints.ToDictionary(e => OnboardApiCatalogue.ServiceName(connection, e), e => (Endpoint: e, There: There(discovery, domain, e)),
            StringComparer.Ordinal);

        var target = present.Values.Any(p => p.There)
            ? new BowireReachability(BowireReachabilityState.Reachable, "", [])
            : settling
                ? new BowireReachability(BowireReachabilityState.Unknown, starting, [])
                : new BowireReachability(BowireReachabilityState.Unreachable,
                    $"Nothing that '{connection.Name}' talks to is on DDS domain {domain}.", []);

        return target with
        {
            Services = [.. services.Select(name =>
            {
                if (!present.TryGetValue(name, out var p))
                    return new BowireServiceReachability(name, BowireReachabilityState.Unknown, $"Connection '{connection.Name}' has no endpoint '{name}'.");
                if (p.There) return new BowireServiceReachability(name, BowireReachabilityState.Reachable, "");
                if (settling) return new BowireServiceReachability(name, BowireReachabilityState.Unknown, starting);
                var counterpart = p.Endpoint.Role == OnboardApiRole.Service ? "client" : "service";
                return new BowireServiceReachability(name, BowireReachabilityState.Unreachable,
                    $"No {counterpart} of {p.Endpoint.Interface} '{p.Endpoint.InstanceName}' on DDS domain {domain}.");
            })],
        };
    }

    /// <summary>
    /// The first look, then a look at each tick, reported when it differs from
    /// the last; ends when <paramref name="tick"/> says false.
    /// </summary>
    public static async IAsyncEnumerable<BowireReachability> Watch(Func<BowireReachability> look,
        Func<CancellationToken, ValueTask<bool>> tick, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(look);
        ArgumentNullException.ThrowIfNull(tick);
        var last = look();
        yield return last;
        while (await tick(ct).ConfigureAwait(false))
        {
            var next = look();
            if (Same(next, last)) continue;
            last = next;
            yield return next;
        }
    }

    /// <summary>Whether two looks say the same: the watch reports only changes.</summary>
    public static bool Same(BowireReachability a, BowireReachability b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Target == b.Target && a.Reason == b.Reason && a.Services.SequenceEqual(b.Services);
    }

    private static bool There(IOnboardApiDiscovery discovery, int domain, OnboardApiEndpointConfig endpoint)
        => discovery.Find(domain, endpoint.Interface, services: endpoint.Role == OnboardApiRole.Client)
            .Any(p => string.Equals(p.InstanceName, endpoint.InstanceName, StringComparison.Ordinal));

    private static BowireReachability Unreachable(IReadOnlyList<string> services, string reason)
        => new(BowireReachabilityState.Unreachable, reason,
            [.. services.Select(s => new BowireServiceReachability(s, BowireReachabilityState.Unreachable, reason))]);
}
