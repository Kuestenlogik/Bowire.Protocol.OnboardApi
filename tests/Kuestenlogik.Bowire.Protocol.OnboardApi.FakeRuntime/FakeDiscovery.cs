// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections;
using System.Collections.Generic;

namespace onboardapidotnet
{
    /// <summary>
    /// The fake's DDS discovery, in the shape the runtime offers it
    /// (<c>ddkit_actors_SessionFactory.instance().getSession(domain)</c>, then
    /// <c>findServices</c> / <c>findClients</c> by module name): it lists the
    /// members of the fake bus.
    /// </summary>
    public class ddkit_actors_SessionFactory : IDisposable
    {
        private static readonly ddkit_actors_SessionFactory Instance = new ddkit_actors_SessionFactory();

        public static ddkit_actors_SessionFactory instance() => Instance;

        public ddkit_actors_Session getSession(int domain) => new ddkit_actors_Session(domain);

        public void Dispose() { }
    }

    public class ddkit_actors_Session : IDisposable
    {
        private readonly int _domain;

        internal ddkit_actors_Session(int domain) { _domain = domain; }

        public std_vector_ddkit_actors_ActorInfo findServices(string module) => Find(module, true);

        public std_vector_ddkit_actors_ActorInfo findClients(string module) => Find(module, false);

        // The runtime has this overload too; the plugin must pick the one-argument form.
        public std_vector_ddkit_actors_ActorInfo findClients(string module, string name) => Find(module, false);

        private std_vector_ddkit_actors_ActorInfo Find(string module, bool services)
        {
            var iface = module.StartsWith("M_", StringComparison.Ordinal) ? module.Substring(2) : module;
            var found = new List<ddkit_actors_ActorInfo>();
            foreach (var name in FakeBus.MembersOf(_domain, iface, services))
                found.Add(new ddkit_actors_ActorInfo
                {
                    actorId = name, procName = "fake", processId = 1, hostName = "localhost",
                    config = new ActorConfiguration { module = module, isService = services, domain = _domain, serviceName = name },
                });
            return new std_vector_ddkit_actors_ActorInfo(found);
        }

        public void Dispose() { }
    }

    public class std_vector_ddkit_actors_ActorInfo : IEnumerable<ddkit_actors_ActorInfo>, IDisposable
    {
        private readonly List<ddkit_actors_ActorInfo> _items;

        internal std_vector_ddkit_actors_ActorInfo(List<ddkit_actors_ActorInfo> items) { _items = items; }

        public IEnumerator<ddkit_actors_ActorInfo> GetEnumerator() => _items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public void Dispose() { }
    }

    public class ddkit_actors_ActorInfo : IDisposable
    {
        public string actorId { get; set; } = "";
        public string clientName { get; set; } = "";
        public ActorConfiguration config { get; set; } = new ActorConfiguration();
        public string procName { get; set; } = "";
        public int processId { get; set; }
        public string hostName { get; set; } = "";

        public void Dispose() { }
    }

    public class ActorConfiguration
    {
        public string module { get; set; } = "";
        public bool isService { get; set; }
        public int domain { get; set; }
        public string serviceName { get; set; } = "";
    }
}
