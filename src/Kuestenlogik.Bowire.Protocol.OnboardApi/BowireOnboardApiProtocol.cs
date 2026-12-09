// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Models;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Kuestenlogik.Bowire.Security;
using Microsoft.Extensions.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi;

/// <summary>
/// The onboardapi protocol: the interfaces of a DDS domain as services, their
/// messages sent by hand and received as streams. It runs on the user's own
/// onboardapi .NET runtime (<c>Bowire:Plugins:OnboardApi:RuntimePath</c>),
/// which Bowire does not ship. A connection is reached as
/// <c>onboardapi://{connection name}</c>.
/// </summary>
public sealed class BowireOnboardApiProtocol : IBowireProtocol, IBowireSecurityChecks, IAsyncDisposable
{
    /// <summary>The scheme of a connection's server URL.</summary>
    public const string Scheme = "onboardapi";

    private OnboardApiOptions _options = new(null, []);

    /// <inheritdoc />
    public string Name => "onboardapi";

    /// <inheritdoc />
    public string Id => "onboardapi";

    /// <inheritdoc />
    public string IconSvg => """<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="3"/><path d="M12 2v4M12 18v4M2 12h4M18 12h4"/></svg>""";

    /// <inheritdoc />
    public string Description => Status ?? "onboardapi interfaces on a DDS domain, through your own onboardapi runtime.";

    /// <summary>What keeps the plugin from offering anything, or <c>null</c> when it is ready.</summary>
    public string? Status { get; private set; }

    /// <inheritdoc />
    public void Initialize(IServiceProvider? serviceProvider)
    {
        var configuration = serviceProvider?.GetService(typeof(IConfiguration)) as IConfiguration;
        _options = configuration is null
            ? new OnboardApiOptions(null, [])
            : OnboardApiOptions.Bind(configuration.GetSection(OnboardApiOptions.SectionName));
        Status = _options.RuntimePath is null
            ? $"No onboardapi runtime configured. Download the onboardapidotnet package from the onboardapi releases, accept its licence, and set {OnboardApiOptions.SectionName}:RuntimePath to the .nupkg or its extracted folder."
            : null;
    }

    /// <inheritdoc />
    public Task<List<BowireServiceInfo>> DiscoverAsync(string serverUrl, bool showInternalServices, CancellationToken ct = default)
    {
        if (ConnectionFor(serverUrl) is null || Status is not null) return Task.FromResult(new List<BowireServiceInfo>());
        return Task.FromResult(new List<BowireServiceInfo>());
    }

    /// <inheritdoc />
    public Task<InvokeResult> InvokeAsync(string serverUrl, string service, string method, List<string> jsonMessages,
        bool showInternalServices, Dictionary<string, string>? metadata = null, CancellationToken ct = default)
        => throw new InvalidOperationException(Status ?? "Sending is not available yet.");

    /// <inheritdoc />
    public IAsyncEnumerable<string> InvokeStreamAsync(string serverUrl, string service, string method, List<string> jsonMessages,
        bool showInternalServices, Dictionary<string, string>? metadata = null, CancellationToken ct = default)
        => throw new InvalidOperationException(Status ?? "Streams are not available yet.");

    /// <inheritdoc />
    public Task<IBowireChannel?> OpenChannelAsync(string serverUrl, string service, string method,
        bool showInternalServices, Dictionary<string, string>? metadata = null, CancellationToken ct = default)
        => Task.FromResult<IBowireChannel?>(null);

    /// <inheritdoc />
    public Task<IReadOnlyList<BowireSecurityCheckResult>> RunSecurityChecksAsync(BowireSecurityCheckContext context, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<BowireSecurityCheckResult>>([]);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The configured connection <paramref name="serverUrl"/> names, or <c>null</c>.</summary>
    internal OnboardApiConnection? ConnectionFor(string serverUrl)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return _options.Connections.FirstOrDefault(c => string.Equals(c.Name, uri.Host, StringComparison.OrdinalIgnoreCase));
    }
}
