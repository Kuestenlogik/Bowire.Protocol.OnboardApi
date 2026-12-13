// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace onboardapidotnet
{
    /// <summary>
    /// What the tests ask of the fake: how many endpoints an instance name
    /// created, whether callbacks were lost, and a create that fails once.
    /// Keyed by instance name, so parallel tests stay apart.
    /// </summary>
    public static class FakeRuntimeState
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, int> Created = new Dictionary<string, int>();
        private static readonly HashSet<string> FailOnce = new HashSet<string>();

        public static int CreatedCount(string name)
        {
            lock (Gate) return Created.TryGetValue(name, out var n) ? n : 0;
        }

        public static int Members(string name) => FakeBus.Members(name);

        /// <summary>A participant on the bus as another process would announce it, for discovery: no callbacks.</summary>
        public static IDisposable Announce(int domain, string iface, string name, bool isService)
            => FakeBus.Join(domain, iface, name, isService, Announced);

        private static readonly object Announced = new object();

        public static int LostCallbacks(string name) => FakeBus.LostCallbacks(name);

        /// <summary>The next create with <paramref name="name"/> throws, as a runtime whose network is not up yet.</summary>
        public static void FailNextCreate(string name)
        {
            lock (Gate) FailOnce.Add(name);
        }

        internal static void OnCreate(string name)
        {
            lock (Gate)
            {
                if (FailOnce.Remove(name)) throw new InvalidOperationException("The DDS participant could not be created.");
                Created[name] = (Created.TryGetValue(name, out var n) ? n : 0) + 1;
            }
        }
    }
}
