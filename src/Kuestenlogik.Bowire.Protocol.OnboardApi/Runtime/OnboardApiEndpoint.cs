// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>
/// One client or service created with the runtime's <c>create(domainId,
/// name, callbacks)</c>. Sends go through its <c>send()</c>; what reaches its
/// callbacks — on the runtime's threads — fans out to every subscriber of the
/// message, each with a bounded buffer that drops the oldest frame when the
/// subscriber falls behind.
/// </summary>
internal sealed class OnboardApiEndpoint : IAsyncDisposable, IDisposable
{
    private const int BufferSize = 256;

    private readonly OnboardApiInterface _interface;
    private readonly OnboardApiDirection _sends;
    private readonly object _handle;
    private readonly object _sender;

    // The runtime's create gets the callbacks but need not keep them alive
    // (a wrapper may pass only a native pointer on): the endpoint does, for
    // as long as the runtime may call them.
    private readonly object _callbacks;
    private readonly ConcurrentDictionary<Guid, Subscriber> _subscribers = new();
    private readonly ConcurrentDictionary<string, OnboardApiMessage> _received;
    private readonly List<(string Message, int Count, TaskCompletionSource Reached)> _waits = [];
    // #10: a send and the disposal never overlap, so the runtime never sends on a disposed handle.
    private readonly Lock _gate = new();
    private long _dropped;
    private int _disposed;

    private sealed record Subscriber(string Message, Channel<string> Frames);

    public OnboardApiEndpoint(OnboardApiInterface iface, OnboardApiEndpointConfig config, int domainId)
    {
        ArgumentNullException.ThrowIfNull(iface);
        ArgumentNullException.ThrowIfNull(config);
        _interface = iface;
        Role = config.Role;
        _sends = config.Role == OnboardApiRole.Client ? OnboardApiDirection.ToService : OnboardApiDirection.ToClient;
        _received = new(iface.Messages.Where(m => m.Direction != _sends).ToDictionary(m => m.Name, StringComparer.Ordinal));

        var (side, callbacks) = config.Role == OnboardApiRole.Client
            ? (iface.ClientType, iface.ClientCallbacks)
            : (iface.ServiceType, iface.ServiceCallbacks);
        if (side is null || callbacks is null)
        {
            throw new InvalidOperationException(
                $"The onboardapi runtime has no {(config.Role == OnboardApiRole.Client ? "client" : "service")} side for {iface.Name}.");
        }
        var create = side.GetMethod("create", BindingFlags.Public | BindingFlags.Static, [typeof(int), typeof(string), callbacks])
            ?? throw new InvalidOperationException($"M_{iface.Name}_{side.Name} has no create(int, string, {callbacks.Name}).");
        _callbacks = OnboardApiCallbackFactory.Create(callbacks, OnMessage);
        _handle = Unwrap(() => create.Invoke(null, [domainId, config.InstanceName, _callbacks]))
            ?? throw new InvalidOperationException($"{side.Name}.create returned nothing.");
        try
        {
            _sender = Unwrap(() => side.GetMethod("send", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)!.Invoke(_handle, null))
                ?? throw new InvalidOperationException($"{side.Name}.send() returned nothing.");
        }
        catch
        {
            (_handle as IDisposable)?.Dispose();
            throw;
        }
    }

    /// <summary>The interface's name.</summary>
    public string Interface => _interface.Name;

    /// <summary>Whether this endpoint receives <paramref name="name"/>.</summary>
    public bool Receivable(string name) => _received.ContainsKey(name);

    /// <summary>Bowire's role on this endpoint.</summary>
    public OnboardApiRole Role { get; }

    /// <summary>Frames dropped because a subscriber fell behind.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>The message <paramref name="name"/> this endpoint can send, or <c>null</c>.</summary>
    public OnboardApiMessage? Sendable(string name)
        => _interface.Messages.FirstOrDefault(m => m.Direction == _sends && m.Send is not null && string.Equals(m.Name, name, StringComparison.Ordinal));

    /// <summary>Sends <paramref name="message"/> with <paramref name="args"/> through the runtime.</summary>
    public Task SendAsync(string message, object?[] args)
    {
        var sendable = Sendable(message)
            ?? throw new InvalidOperationException($"{_interface.Name} as {Role} does not send '{message}'.");
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            Unwrap(() => sendable.Send!.Invoke(_sender, args));
        }
        return Task.CompletedTask;
    }

    /// <summary>The frames of <paramref name="message"/> as they arrive, as JSON.</summary>
    public async IAsyncEnumerable<string> Subscribe(string message, [EnumeratorCancellation] CancellationToken ct)
    {
        // #10: a subscription on a disposed endpoint fails at once instead of waiting to be cancelled.
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!_received.ContainsKey(message))
            throw new InvalidOperationException($"{_interface.Name} as {Role} does not receive '{message}'.");
        var id = Guid.NewGuid();
        var frames = Channel.CreateBounded<string>(new BoundedChannelOptions(BufferSize)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        }, _ => Interlocked.Increment(ref _dropped));
        _subscribers[id] = new Subscriber(message, frames);
        // Disposed between the check and the registration: Dispose may have missed this subscriber.
        if (Volatile.Read(ref _disposed) != 0) frames.Writer.TryComplete();
        SignalWaits(message);
        try
        {
            await foreach (var frame in frames.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return frame;
        }
        finally
        {
            _subscribers.TryRemove(id, out _);
        }
    }

    /// <summary>How many subscribers <paramref name="message"/> has.</summary>
    public int SubscriberCount(string message) => _subscribers.Values.Count(s => s.Message == message);

    /// <summary>Completes when <paramref name="message"/> has at least <paramref name="count"/> subscribers.</summary>
    public Task SubscriberCountReached(string message, int count)
    {
        lock (_waits)
        {
            if (SubscriberCount(message) >= count) return Task.CompletedTask;
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waits.Add((message, count, reached));
            return reached.Task;
        }
    }

    private void SignalWaits(string message)
    {
        lock (_waits)
        {
            var have = SubscriberCount(message);
            foreach (var wait in _waits.Where(w => w.Message == message && have >= w.Count).ToList())
            {
                wait.Reached.TrySetResult();
                _waits.Remove(wait);
            }
        }
    }

    /// <summary>
    /// The callbacks' sink, on a runtime thread. It never throws back into the
    /// runtime: a message that cannot be rendered is dropped and counted.
    /// </summary>
    private void OnMessage(string name, object?[] args)
    {
        try
        {
            if (_disposed != 0 || !_received.TryGetValue(name, out var message)) return;
            string? json = null;
            foreach (var subscriber in _subscribers.Values)
            {
                if (subscriber.Message != name) continue;
                json ??= OnboardApiMessageCodec.ToJson(message, args);
                subscriber.Frames.Writer.TryWrite(json);
            }
        }
#pragma warning disable CA1031 // Do not catch general exception types — nothing may escape into the runtime's thread.
        catch (Exception)
#pragma warning restore CA1031
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            foreach (var subscriber in _subscribers.Values) subscriber.Frames.Writer.TryComplete();
            // The runtime's clients and services are IDisposable; the callbacks
            // stay referenced until here, after the runtime has let them go.
            (_handle as IDisposable)?.Dispose();
            GC.KeepAlive(_callbacks);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>The runtime's own exception instead of reflection's wrapper.</summary>
    private static object? Unwrap(Func<object?> call)
    {
        try
        {
            return call();
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
