// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Threading;

namespace onboardapidotnet
{
    /// <summary>
    /// The fake's wire: what one side sends reaches the other side's callbacks
    /// of the same domain, interface and instance name, on a thread-pool
    /// thread, as a real runtime delivers on threads of its own.
    /// </summary>
    internal static class FakeBus
    {
        private static readonly object Gate = new object();
        private static readonly List<Entry> Entries = new List<Entry>();

        private sealed class Entry
        {
            public int Domain;
            public string Interface = "";
            public string Name = "";
            public bool IsService;
            // Like a wrapper that passes only a native pointer on, the bus
            // does not keep the callbacks alive: the caller must.
            public WeakReference<object> Callbacks = null!;
        }

        private static readonly Dictionary<string, int> Lost = new Dictionary<string, int>();

        /// <summary>Deliveries to <paramref name="name"/> that found their callbacks collected: a crash on a real runtime.</summary>
        public static int LostCallbacks(string name)
        {
            lock (Gate) return Lost.TryGetValue(name, out var n) ? n : 0;
        }

        /// <summary>Members of an instance name on the bus.</summary>
        public static int Members(string name)
        {
            lock (Gate) return Entries.FindAll(e => e.Name == name).Count;
        }

        /// <summary>The instance names on the bus for a domain, interface and role, one per member.</summary>
        public static List<string> MembersOf(int domain, string iface, bool isService)
        {
            var names = new List<string>();
            lock (Gate)
                foreach (var e in Entries)
                    if (e.Domain == domain && e.Interface == iface && e.IsService == isService) names.Add(e.Name);
            return names;
        }

        public static IDisposable Join(int domain, string iface, string name, bool isService, object callbacks)
        {
            var entry = new Entry { Domain = domain, Interface = iface, Name = name, IsService = isService, Callbacks = new WeakReference<object>(callbacks) };
            lock (Gate) Entries.Add(entry);
            return new Leave(entry);
        }

        public static void Deliver(int domain, string iface, string name, bool toServices, Action<object> call)
        {
            List<object> targets;
            lock (Gate)
            {
                targets = new List<object>();
                foreach (var e in Entries)
                    if (e.Domain == domain && e.Interface == iface && e.Name == name && e.IsService == toServices)
                    {
                        if (e.Callbacks.TryGetTarget(out var target)) targets.Add(target);
                        else Lost[name] = (Lost.TryGetValue(name, out var n) ? n : 0) + 1;
                    }
            }
            foreach (var target in targets)
                ThreadPool.QueueUserWorkItem(_ => call(target));
        }

        private sealed class Leave : IDisposable
        {
            private Entry? _entry;
            public Leave(Entry entry) { _entry = entry; }
            public void Dispose()
            {
                var entry = Interlocked.Exchange(ref _entry, null);
                if (entry is null) return;
                lock (Gate) Entries.Remove(entry);
            }
        }
    }
}
