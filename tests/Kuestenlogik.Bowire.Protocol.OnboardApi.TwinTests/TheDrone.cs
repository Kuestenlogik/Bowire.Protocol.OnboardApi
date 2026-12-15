// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests;

/// <summary>
/// The tests that fly the twin's one drone (#30). A stick deflected by one aborts the mission another flies, as the
/// twin's hand take-over should: they share a device that takes one pilot at a time, so they run one after the
/// other; the twin's other tests stay parallel to them.
/// </summary>
internal static class TheDrone
{
    /// <summary>The collection's name.</summary>
    public const string Name = "The twin's drone";
}
