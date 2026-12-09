// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>
/// The endpoints of all connections, one per connection, interface and
/// role, created on first use and disposed with the plugin (R4).
/// </summary>
internal sealed class OnboardApiEndpoints(IReadOnlyList<OnboardApiInterface> catalogue) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<(string Connection, string Interface, OnboardApiRole Role), Lazy<OnboardApiEndpoint>> _endpoints = new();

    /// <summary>The runtime's interfaces.</summary>
    public IReadOnlyList<OnboardApiInterface> Catalogue { get; } = catalogue;

    /// <summary>The endpoint of <paramref name="endpoint"/> on <paramref name="connection"/>.</summary>
    public OnboardApiEndpoint Get(OnboardApiConnection connection, OnboardApiEndpointConfig endpoint)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(endpoint);
        var key = (connection.Name, endpoint.Interface, endpoint.Role);
        return _endpoints.GetOrAdd(key, _ => new Lazy<OnboardApiEndpoint>(() =>
        {
            var iface = Catalogue.FirstOrDefault(i => string.Equals(i.Name, endpoint.Interface, StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"The onboardapi runtime has no interface '{endpoint.Interface}'.");
            return new OnboardApiEndpoint(iface, endpoint, connection.DomainId);
        })).Value;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var endpoint in _endpoints.Values.Where(e => e.IsValueCreated))
            await endpoint.Value.DisposeAsync().ConfigureAwait(false);
        _endpoints.Clear();
    }
}
