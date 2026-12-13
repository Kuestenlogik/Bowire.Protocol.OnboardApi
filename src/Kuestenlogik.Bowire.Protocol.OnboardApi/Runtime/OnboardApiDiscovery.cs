// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>A participant DDS discovery found: an endpoint of some process on the domain.</summary>
/// <param name="InstanceName">The instance name it was created with (the runtime's <c>config.serviceName</c>).</param>
/// <param name="Process">The process it runs in.</param>
/// <param name="ProcessId">That process's id.</param>
/// <param name="Host">The host it runs on.</param>
internal sealed record OnboardApiPeer(string InstanceName, string Process, int ProcessId, string Host);

/// <summary>
/// What DDS discovery sees on a domain (Bowire#1215). Looking sends nothing:
/// discovery is what the DDS participants announce to each other anyway.
/// </summary>
internal interface IOnboardApiDiscovery : IDisposable
{
    /// <summary>The services (<paramref name="services"/>) or clients of <paramref name="interfaceName"/> on a domain.</summary>
    IReadOnlyList<OnboardApiPeer> Find(int domainId, string interfaceName, bool services);

    /// <summary>When the discovery session of a domain opened; opens it when it is not yet.</summary>
    DateTimeOffset OpenedAt(int domainId);
}

/// <summary>
/// Discovery through the loaded runtime's <c>ddkit_actors_SessionFactory</c>:
/// one session per domain, kept open so discovery has seen the domain by the
/// time it is asked.
/// </summary>
internal sealed class OnboardApiRuntimeDiscovery : IOnboardApiDiscovery
{
    private readonly MethodInfo _instance;
    private readonly MethodInfo _getSession;
    private readonly MethodInfo _findServices;
    private readonly MethodInfo _findClients;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<int, (object Session, DateTimeOffset OpenedAt)> _sessions = [];
    private bool _disposed;

    private OnboardApiRuntimeDiscovery(MethodInfo instance, MethodInfo getSession, MethodInfo findServices, MethodInfo findClients, TimeProvider time)
    {
        _instance = instance;
        _getSession = getSession;
        _findServices = findServices;
        _findClients = findClients;
        _time = time;
    }

    /// <summary>The runtime's discovery, or <c>null</c> when this runtime has none.</summary>
    public static OnboardApiRuntimeDiscovery? TryCreate(Assembly runtime, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(time);
        var factory = runtime.GetType("onboardapidotnet.ddkit_actors_SessionFactory");
        var session = runtime.GetType("onboardapidotnet.ddkit_actors_Session");
        var instance = factory?.GetMethod("instance", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
        var getSession = factory?.GetMethod("getSession", BindingFlags.Public | BindingFlags.Instance, [typeof(int)]);
        // findClients has a two-argument form too: take the one that takes the module alone.
        var findServices = session?.GetMethod("findServices", BindingFlags.Public | BindingFlags.Instance, [typeof(string)]);
        var findClients = session?.GetMethod("findClients", BindingFlags.Public | BindingFlags.Instance, [typeof(string)]);
        return instance is null || getSession is null || findServices is null || findClients is null
            ? null
            : new OnboardApiRuntimeDiscovery(instance, getSession, findServices, findClients, time);
    }

    /// <inheritdoc />
    public DateTimeOffset OpenedAt(int domainId)
    {
        lock (_gate) return Open(domainId).OpenedAt;
    }

    /// <inheritdoc />
    public IReadOnlyList<OnboardApiPeer> Find(int domainId, string interfaceName, bool services)
    {
        ArgumentNullException.ThrowIfNull(interfaceName);
        lock (_gate)
        {
            var session = Open(domainId).Session;
            var found = Call(services ? _findServices : _findClients, session, ["M_" + interfaceName]);
            try
            {
                var peers = new List<OnboardApiPeer>();
                foreach (var actor in (IEnumerable)found!)
                {
                    try
                    {
                        peers.Add(Peer(actor));
                    }
                    finally
                    {
                        (actor as IDisposable)?.Dispose();
                    }
                }
                return peers;
            }
            finally
            {
                (found as IDisposable)?.Dispose();
            }
        }
    }

    private (object Session, DateTimeOffset OpenedAt) Open(int domainId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_sessions.TryGetValue(domainId, out var open)) return open;
        var factory = Call(_instance, null, []);
        var session = Call(_getSession, factory, [domainId])
            ?? throw new InvalidOperationException($"The onboardapi runtime opened no discovery session for DDS domain {domainId}.");
        open = (session, _time.GetUtcNow());
        _sessions[domainId] = open;
        return open;
    }

    private static OnboardApiPeer Peer(object actor)
    {
        object? Read(object target, string name) => target.GetType().GetProperty(name)?.GetValue(target);
        var config = Read(actor, "config");
        return new OnboardApiPeer(
            (config is null ? null : Read(config, "serviceName") as string) ?? "",
            Read(actor, "procName") as string ?? "",
            Read(actor, "processId") is int id ? id : 0,
            Read(actor, "hostName") as string ?? "");
    }

    /// <summary>A reflected call whose exception is the runtime's own, not the reflection wrapper.</summary>
    private static object? Call(MethodInfo method, object? target, object?[] args)
    {
        try
        {
            return method.Invoke(target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var (session, _) in _sessions.Values) (session as IDisposable)?.Dispose();
            _sessions.Clear();
        }
    }
}
