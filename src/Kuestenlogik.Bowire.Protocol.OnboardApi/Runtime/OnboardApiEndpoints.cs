// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>
/// The endpoints of all connections, one per connection, interface and
/// role, created on first use and disposed with the plugin (R4).
/// </summary>
internal sealed class OnboardApiEndpoints(IReadOnlyList<OnboardApiInterface> catalogue) : IAsyncDisposable, IDisposable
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
        var lazy = _endpoints.GetOrAdd(key, _ => new Lazy<OnboardApiEndpoint>(() =>
        {
            var iface = Catalogue.FirstOrDefault(i => string.Equals(i.Name, endpoint.Interface, StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"The onboardapi runtime has no interface '{endpoint.Interface}'.");
            return new OnboardApiEndpoint(iface, endpoint, connection.DomainId);
        }));
        try
        {
            return lazy.Value;
        }
        catch
        {
            // A create that failed (the network not up yet) is tried again
            // on the next use instead of failing until the process restarts.
            _endpoints.TryRemove(KeyValuePair.Create(key, lazy));
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var endpoint in _endpoints.Values.Where(e => e.IsValueCreated))
            endpoint.Value.Dispose();
        _endpoints.Clear();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
