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
                endpoints.Add(new OnboardApiEndpointConfig(e["Interface"] ?? "", e["InstanceName"] ?? "", role));
            }
            connections.Add(new OnboardApiConnection(
                name,
                domain,
                bool.TryParse(c["AllowSend"], out var send) && send,
                bool.TryParse(c["TrustedNetwork"], out var trusted) && trusted,
                endpoints)
            {
                ConfigPath = c.Path,
            });
        }
        var path = section["RuntimePath"];
        return new OnboardApiOptions(string.IsNullOrWhiteSpace(path) ? null : path, connections) { Problems = problems };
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

    /// <summary>Equality over the endpoint list's contents.</summary>
    public bool Equals(OnboardApiConnection? other)
        => other is not null && Name == other.Name && DomainId == other.DomainId && AllowSend == other.AllowSend
            && TrustedNetwork == other.TrustedNetwork && Endpoints.SequenceEqual(other.Endpoints);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Name, DomainId);
}

/// <summary>An interface Bowire takes part in on a connection.</summary>
/// <param name="Interface">The interface name, as in <c>M_{Interface}_Client</c>.</param>
/// <param name="InstanceName">The name passed to the runtime's <c>create</c>.</param>
/// <param name="Role">Whether Bowire is a client or the service of the interface.</param>
internal sealed record OnboardApiEndpointConfig(string Interface, string InstanceName, OnboardApiRole Role);

/// <summary>Bowire's side of an interface.</summary>
internal enum OnboardApiRole
{
    /// <summary>Sends <c>Cmd/Config/Notify/Request</c>, receives <c>Report/Event/Response/Stream</c>.</summary>
    Client,

    /// <summary>Sends <c>Report/Event/Response/Stream</c>, receives <c>Cmd/Config/Notify/Request</c>.</summary>
    Service,
}
