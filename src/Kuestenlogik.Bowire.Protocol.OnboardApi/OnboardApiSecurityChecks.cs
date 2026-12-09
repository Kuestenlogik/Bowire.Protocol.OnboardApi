// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Kuestenlogik.Bowire.Security;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi;

/// <summary>The plugin's security checks for an <c>onboardapi://</c> target.</summary>
internal static class OnboardApiSecurityChecks
{
    public const string SendUntrustedId = "ONBOARDAPI-SEND-UNTRUSTED";

    /// <summary>The checks for <paramref name="connection"/>.</summary>
    public static IReadOnlyList<BowireSecurityCheckResult> For(OnboardApiConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        const string title = "Sending to onboardapi devices on an untrusted network";
        const string owasp = "API8:2023";
        if (connection.AllowSend && !connection.TrustedNetwork)
        {
            return
            [
                new BowireSecurityCheckResult(SendUntrustedId, title, owasp, BowireSecurityCheckStatus.Vulnerable,
                    $"Connection '{connection.Name}' (domain {connection.DomainId}) may send, and its network is not marked trusted. "
                    + "DDS carries no authentication here, so anyone on the segment can send to the same devices.")
                {
                    Severity = "critical",
                    Remediation = "Keep AllowSend off, or set TrustedNetwork on the connection only when it runs on an isolated segment.",
                },
            ];
        }
        return
        [
            new BowireSecurityCheckResult(SendUntrustedId, title, owasp, BowireSecurityCheckStatus.Safe,
                connection.AllowSend
                    ? $"Connection '{connection.Name}' sends only on a network marked trusted."
                    : $"Connection '{connection.Name}' does not send."),
        ];
    }
}
