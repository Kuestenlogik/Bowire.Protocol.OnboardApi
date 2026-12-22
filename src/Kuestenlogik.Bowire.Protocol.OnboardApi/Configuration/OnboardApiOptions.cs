// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;

/// <summary>
/// The plugin's configuration, section <c>Bowire:Plugins:OnboardApi</c>: where
/// the user's onboardapi runtime lies and which connections Bowire makes.
/// Nothing here has a default in code; an empty section means no connections.
/// </summary>
/// <param name="RuntimePath">The user's <c>onboardapidotnet</c> package (<c>.nupkg</c>) or its extracted folder.</param>
/// <param name="Connections">One entry per domain Bowire joins.</param>
internal sealed record OnboardApiOptions(string? RuntimePath, IReadOnlyList<OnboardApiConnection> Connections)
{
    /// <summary>The configuration section the options are read from.</summary>
    public const string SectionName = "Bowire:Plugins:OnboardApi";

    /// <summary>Settings that could not be read, each naming its key; what they belong to is left out.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Reads the options from <paramref name="section"/>.</summary>
    public static OnboardApiOptions Bind(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var problems = new List<string>();
        var connections = new List<OnboardApiConnection>();
        foreach (var c in section.GetSection("Connections").GetChildren())
        {
            var name = c["Name"] ?? "";
            if (name.Length == 0) continue;
            if (!int.TryParse(c["DomainId"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var domain) || domain < 0)
            {
                problems.Add($"Connection '{name}' is left out: {c.Path}:DomainId must be a domain number, not '{c["DomainId"]}'.");
                continue;
            }
            var endpoints = new List<OnboardApiEndpointConfig>();
            foreach (var e in c.GetSection("Endpoints").GetChildren())
            {
                if (!Enum.TryParse<OnboardApiRole>(e["Role"], ignoreCase: true, out var role) || !Enum.IsDefined(role)
                    || int.TryParse(e["Role"], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    problems.Add($"Endpoint '{e["Interface"]}' of connection '{name}' is left out: {e.Path}:Role must be Client or Service, not '{e["Role"]}'.");
                    continue;
                }
                endpoints.Add(new OnboardApiEndpointConfig(e["Interface"] ?? "", e["InstanceName"] ?? "", role)
                {
                    FreshStreams = FreshStreams(e, problems),
                });
            }
            var interval = Milliseconds(c, "ReachabilityIntervalMs", name, problems);
            var settle = Milliseconds(c, "DiscoverySettleMs", name, problems);
            connections.Add(new OnboardApiConnection(
                name,
                domain,
                bool.TryParse(c["AllowSend"], out var send) && send,
                bool.TryParse(c["TrustedNetwork"], out var trusted) && trusted,
                endpoints)
            {
                ConfigPath = c.Path,
                ReachabilityIntervalMs = interval,
                DiscoverySettleMs = settle,
            });
        }
        var path = section["RuntimePath"];
        return new OnboardApiOptions(string.IsNullOrWhiteSpace(path) ? null : path, connections) { Problems = problems };
    }

    /// <summary>A connection's millisecond setting: absent is 0, anything but a whole number from 0 is a problem and reads 0.</summary>

    /// <summary>#19: an endpoint's fresh streams; one that cannot be read is left out and named.</summary>
    private static List<OnboardApiFreshStream> FreshStreams(IConfigurationSection endpoint, List<string> problems)
    {
        var fresh = new List<OnboardApiFreshStream>();
        foreach (var f in endpoint.GetSection("FreshStreams").GetChildren())
        {
            var message = f["Message"];
            var path = f["TimestampPath"];
            var tolerance = 0;
            if (string.IsNullOrEmpty(message) || string.IsNullOrEmpty(path)
                || (f["ToleranceMs"] is { Length: > 0 } t && (!int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out tolerance) || tolerance < 0)))
            {
                problems.Add($"A fresh stream is left out: {f.Path} needs Message, TimestampPath and, if set, ToleranceMs as milliseconds from 0.");
                continue;
            }
            fresh.Add(new OnboardApiFreshStream(message, path, tolerance));
        }
        return fresh;
    }
    private static int Milliseconds(IConfigurationSection connection, string key, string name, List<string> problems)
    {
        var text = connection[key];
        if (string.IsNullOrWhiteSpace(text)) return 0;
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) && ms >= 0) return ms;
        problems.Add($"Connection '{name}': {connection.Path}:{key} must be a whole number of milliseconds from 0, not '{text}'; it is left at 0.");
        return 0;
    }
}

/// <summary>One domain Bowire joins, reached in the workbench as <c>onboardapi://{Name}</c>.</summary>
/// <param name="Name">The connection's name, the host part of its server URL.</param>
/// <param name="DomainId">The DDS domain id passed to the runtime's <c>create</c>.</param>
/// <param name="AllowSend">Whether messages may be sent on this connection; off unless configured.</param>
/// <param name="TrustedNetwork">Whether the operator states that the network segment is isolated.</param>
/// <param name="Endpoints">The interfaces Bowire takes part in, each with its role.</param>
internal sealed record OnboardApiConnection(
    string Name, int DomainId, bool AllowSend, bool TrustedNetwork, IReadOnlyList<OnboardApiEndpointConfig> Endpoints)
{
    /// <summary>Where the connection is configured, e.g. <c>Bowire:Plugins:OnboardApi:Connections:0</c>.</summary>
    public string ConfigPath { get; init; } = OnboardApiOptions.SectionName + ":Connections";

    /// <summary>
    /// How often the reachability watch looks at DDS discovery, in milliseconds;
    /// 0 looks once per request (Bowire asks at open and at each take).
    /// </summary>
    public int ReachabilityIntervalMs { get; init; }

    /// <summary>
    /// How long after the discovery session opens an empty result reads as
    /// unknown rather than unreachable: DDS needs a moment to see the domain.
    /// </summary>
    public int DiscoverySettleMs { get; init; }

    /// <summary>Equality over the endpoint list's contents.</summary>
    public bool Equals(OnboardApiConnection? other)
        => other is not null && Name == other.Name && DomainId == other.DomainId && AllowSend == other.AllowSend
            && TrustedNetwork == other.TrustedNetwork && Endpoints.SequenceEqual(other.Endpoints)
            && ReachabilityIntervalMs == other.ReachabilityIntervalMs && DiscoverySettleMs == other.DiscoverySettleMs;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Name, DomainId);
}

/// <summary>An interface Bowire takes part in on a connection.</summary>
/// <param name="Interface">The interface name, as in <c>M_{Interface}_Client</c>.</param>
/// <param name="InstanceName">The name passed to the runtime's <c>create</c>.</param>
/// <param name="Role">Whether Bowire is a client or the service of the interface.</param>
internal sealed record OnboardApiEndpointConfig(string Interface, string InstanceName, OnboardApiRole Role)
{
    /// <summary>
    /// #19: the received messages whose streams start with a current sample: until the first
    /// one taken after the subscription began, older samples (a new subscriber's replay) are left out.
    /// </summary>
    public IReadOnlyList<OnboardApiFreshStream> FreshStreams { get; init; } = [];

    /// <summary>The fresh-stream setting of <paramref name="message"/>, if it has one.</summary>
    public OnboardApiFreshStream? FreshStream(string message)
        => FreshStreams.FirstOrDefault(f => string.Equals(f.Message, message, StringComparison.Ordinal));

    /// <inheritdoc />
    public bool Equals(OnboardApiEndpointConfig? other)
        => other is not null && Interface == other.Interface && InstanceName == other.InstanceName && Role == other.Role
            && FreshStreams.SequenceEqual(other.FreshStreams);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Interface, InstanceName, Role);
}

/// <summary>A received message whose stream starts with a current sample (#19).</summary>
/// <param name="Message">The received message, e.g. <c>ReportPositions</c>.</param>
/// <param name="TimestampPath">Where a message says when it was taken: dotted, <c>[n]</c> for a list entry; seconds and nanoseconds, seconds, or ISO 8601 text.</param>
/// <param name="ToleranceMs">How much older than the subscription a sample may be and still count as current.</param>
internal sealed record OnboardApiFreshStream(string Message, string TimestampPath, int ToleranceMs);

/// <summary>Bowire's side of an interface.</summary>
internal enum OnboardApiRole
{
    /// <summary>Sends <c>Cmd/Config/Notify/Request</c>, receives <c>Report/Event/Response/Stream</c>.</summary>
    Client,

    /// <summary>Sends <c>Report/Event/Response/Stream</c>, receives <c>Cmd/Config/Notify/Request</c>.</summary>
    Service,
}
