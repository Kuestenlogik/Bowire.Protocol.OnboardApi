// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>
/// An endpoint is one created client or service of the runtime; what reaches
/// its callbacks fans out to every subscriber of that message.
/// </summary>
public sealed class EndpointTests : IAsyncDisposable
{
    private readonly OnboardApiEndpoints _endpoints = new(CatalogueTests.FakeCatalogue());
    private readonly string _name = Guid.NewGuid().ToString("N");

    public ValueTask DisposeAsync() => _endpoints.DisposeAsync();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OnboardApiConnection Lab(string connection = "lab", int domain = 7)
        => new(connection, domain, AllowSend: true, TrustedNetwork: false,
            [
                new OnboardApiEndpointConfig("FakeStick", _name, OnboardApiRole.Service),
                new OnboardApiEndpointConfig("FakeStick", _name, OnboardApiRole.Client),
            ]);

    private OnboardApiEndpoint Endpoint(OnboardApiConnection connection, OnboardApiRole role)
        => _endpoints.Get(connection, connection.Endpoints.Single(e => e.Role == role));

    private static object?[] Axis(int index, double value)
        => OnboardApiMessageCodec.ToArguments(
            CatalogueTests.FakeCatalogue().Single(i => i.Name == "FakeStick").Messages.Single(m => m.Name == "ReportAxis"),
            string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $$"""{ "Axis": { "KeyAxisIndex": {{index}}, "Value": {{value}} } }"""));

    /// <summary>Waits until a subscription is registered before the send it must see.</summary>
    private static async Task<Primed> Subscribed(OnboardApiEndpoint endpoint, string message)
    {
        var before = endpoint.SubscriberCount(message);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var e = endpoint.Subscribe(message, cts.Token).GetAsyncEnumerator(cts.Token);
        var primed = new Primed(e, cts);
        await Task.WhenAny(endpoint.SubscriberCountReached(message, before + 1), primed.First).WaitAsync(Ct);
        if (primed.First.IsFaulted) await primed.First; // a refused subscription fails the test, never hangs it
        return primed;
    }

    [Fact]
    public async Task Subscribe_ReceivesWhatTheOtherRoleSends()
    {
        var lab = Lab();
        var client = Endpoint(lab, OnboardApiRole.Client);
        var service = Endpoint(lab, OnboardApiRole.Service);
        await using var frames = await Subscribed(client, "ReportAxis");

        await service.SendAsync("ReportAxis", Axis(1, 0.25));

        Assert.True(await frames.MoveNextAsync());
        using var doc = JsonDocument.Parse(frames.Current);
        Assert.Equal(0.25, doc.RootElement.GetProperty("Axis").GetProperty("Value").GetDouble());
    }

    [Fact]
    public async Task Subscribe_TwoSubscribers_BothReceive()
    {
        var lab = Lab();
        var client = Endpoint(lab, OnboardApiRole.Client);
        await using var a = await Subscribed(client, "ReportAxis");
        await using var b = await Subscribed(client, "ReportAxis");

        await Endpoint(lab, OnboardApiRole.Service).SendAsync("ReportAxis", Axis(0, 1));

        Assert.True(await a.MoveNextAsync());
        Assert.True(await b.MoveNextAsync());
    }

    [Fact]
    public async Task Subscribe_ASubscriberThatLeaves_DoesNotStopTheOthers()
    {
        var lab = Lab();
        var client = Endpoint(lab, OnboardApiRole.Client);
        await using var stays = await Subscribed(client, "ReportAxis");
        using (var leaving = CancellationTokenSource.CreateLinkedTokenSource(Ct))
        {
            var gone = client.Subscribe("ReportAxis", leaving.Token).GetAsyncEnumerator(leaving.Token);
            var pending = gone.MoveNextAsync().AsTask();
            await client.SubscriberCountReached("ReportAxis", 2).WaitAsync(Ct);
            await leaving.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            await gone.DisposeAsync();
        }

        await Endpoint(lab, OnboardApiRole.Service).SendAsync("ReportAxis", Axis(3, 0.5));

        Assert.True(await stays.MoveNextAsync());
        Assert.Equal(1, client.SubscriberCount("ReportAxis"));
    }

    // Review Focus 4: callbacks arrive on runtime threads while subscribers
    // come and go; nothing deadlocks, no exception goes unobserved, and the
    // next subscriber still gets messages.
    [Fact]
    public async Task Callbacks_OnRuntimeThreads_WhileSubscribersComeAndGo_NoUnobservedException()
    {
        var unobserved = 0;
        // The event is process-wide and other tests run in parallel: count
        // only what the endpoint's own code left unobserved.
        void Count(object? s, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.Flatten().InnerExceptions.Any(x => x.StackTrace?.Contains("Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime", StringComparison.Ordinal) == true))
                Interlocked.Increment(ref unobserved);
        }
        TaskScheduler.UnobservedTaskException += Count;
        try
        {
            var lab = Lab();
            var client = Endpoint(lab, OnboardApiRole.Client);
            var service = Endpoint(lab, OnboardApiRole.Service);
            var churn = Task.Run(async () =>
            {
                for (var i = 0; i < 200; i++)
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                    var e = client.Subscribe("ReportAxis", cts.Token).GetAsyncEnumerator(cts.Token);
                    var next = e.MoveNextAsync().AsTask();
                    await cts.CancelAsync();
                    try { await next; } catch (OperationCanceledException) { }
                    await e.DisposeAsync();
                }
            }, Ct);
            for (var i = 0; i < 1000; i++) await service.SendAsync("ReportAxis", Axis(i % 4, 0.1));
            await churn;

            await using var last = await Subscribed(client, "ReportAxis");
            await service.SendAsync("ReportAxis", Axis(0, 0.9));
            Assert.True(await last.MoveNextAsync());
        }
        finally
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            TaskScheduler.UnobservedTaskException -= Count;
        }
        Assert.Equal(0, unobserved);
    }

    // Review Focus 5: two connections to different domains stay apart.
    [Fact]
    public async Task TwoConnections_DifferentDomains_StaySeparate()
    {
        var a = Lab("a", 7);
        var b = Lab("b", 8);
        var bClient = Endpoint(b, OnboardApiRole.Client);
        await using var bFrames = await Subscribed(bClient, "ReportAxis");
        await using var aFrames = await Subscribed(Endpoint(a, OnboardApiRole.Client), "ReportAxis");

        await Endpoint(a, OnboardApiRole.Service).SendAsync("ReportAxis", Axis(1, 0.1));
        Assert.True(await aFrames.MoveNextAsync());
        await Endpoint(b, OnboardApiRole.Service).SendAsync("ReportAxis", Axis(2, 0.2));

        Assert.True(await bFrames.MoveNextAsync());
        using var doc = JsonDocument.Parse(bFrames.Current);
        Assert.Equal(2, doc.RootElement.GetProperty("Axis").GetProperty("KeyAxisIndex").GetInt32());
        Assert.NotSame(Endpoint(a, OnboardApiRole.Client), bClient);
    }

    [Fact]
    public void Get_TheSameEndpointTwice_IsOneEndpoint()
    {
        var lab = Lab();

        Assert.Same(Endpoint(lab, OnboardApiRole.Client), Endpoint(lab, OnboardApiRole.Client));
    }

    /// <summary>#10: a subscription on a disposed endpoint fails at once instead of waiting to be cancelled.</summary>
    [Fact]
    public async Task Subscribe_AfterDispose_FailsAtOnce()
    {
        var client = Endpoint(Lab(), OnboardApiRole.Client);
        await client.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
        {
            await foreach (var _ in client.Subscribe("ReportAxis", Ct)) { }
        }).WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    /// <summary>#10: a send on a disposed endpoint is refused, not handed to a disposed handle.</summary>
    [Fact]
    public async Task Send_AfterDispose_IsRefused()
    {
        var service = Endpoint(Lab(), OnboardApiRole.Service);
        await service.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.SendAsync("ReportAxis", Axis(0, 0.1)));
    }

    /// <summary>#10: sends racing the disposal either go out whole or are refused; nothing else escapes.</summary>
    [Fact]
    public async Task Send_RacingDispose_GoesOutOrIsRefused()
    {
        var service = Endpoint(Lab(), OnboardApiRole.Service);
        using var start = new Barrier(5);

        var senders = Enumerable.Range(0, 4).Select(i => Task.Run(async () =>
        {
            start.SignalAndWait(Ct);
            for (var n = 0; n < 50; n++)
            {
                try { await service.SendAsync("ReportAxis", Axis(i, 0.1)); }
                catch (ObjectDisposedException) { return; }
            }
        }, Ct)).ToList();
        start.SignalAndWait(Ct);
        await service.DisposeAsync();

        await Task.WhenAll(senders).WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    /// <summary>#10: after the endpoints are disposed, none is handed out.</summary>
    [Fact]
    public async Task Get_AfterDispose_IsRefused()
    {
        var endpoints = new OnboardApiEndpoints(CatalogueTests.FakeCatalogue());
        await endpoints.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => endpoints.Get(Lab(), Lab().Endpoints[0]));
    }

    // A message the interface inherits (as MultiMount inherits
    // NotifyAxisRotations from KinematicChain) reaches the subscriber.
    [Fact]
    public async Task InheritedMessage_ReachesTheSubscriber()
    {
        var mount = new OnboardApiConnection("m", 11, AllowSend: true, TrustedNetwork: false,
            [
                new OnboardApiEndpointConfig("FakeMount", _name, OnboardApiRole.Service),
                new OnboardApiEndpointConfig("FakeMount", _name, OnboardApiRole.Client),
            ]);
        await using var frames = await Subscribed(Endpoint(mount, OnboardApiRole.Service), "NotifyAxisRotations");

        var client = Endpoint(mount, OnboardApiRole.Client);
        await client.SendAsync("NotifyAxisRotations", OnboardApiMessageCodec.ToArguments(client.Sendable("NotifyAxisRotations")!,
            """{ "InputSourceClientId": "bowire", "AxisRotations": [ { "AxisId": "Yaw", "Angle": [ -2.0 ] } ] }"""));

        Assert.True(await frames.MoveNextAsync());
        using var doc = JsonDocument.Parse(frames.Current);
        Assert.Equal(-2.0, doc.RootElement.GetProperty("AxisRotations")[0].GetProperty("Angle")[0].GetDouble());
    }

    /// <summary>
    /// A subscription whose first read is started at once (so the subscriber
    /// is registered before the send), and which is cancelled before it is
    /// disposed, as an async iterator with a read in flight must be.
    /// </summary>
    private sealed class Primed : IAsyncEnumerator<string>
    {
        private readonly IAsyncEnumerator<string> _inner;
        private readonly CancellationTokenSource _cts;
        private Task<bool>? _first;

        /// <summary>The first read, started at construction.</summary>
        public Task<bool> First { get; private set; } = Task.FromResult(false);
        private Task<bool>? _pending;

        public Primed(IAsyncEnumerator<string> inner, CancellationTokenSource cts)
        {
            _inner = inner;
            _cts = cts;
            _first = inner.MoveNextAsync().AsTask();
            First = _first;
            _pending = _first;
        }

        public string Current => _inner.Current;

        public ValueTask<bool> MoveNextAsync()
        {
            var first = Interlocked.Exchange(ref _first, null);
            _pending = first ?? _inner.MoveNextAsync().AsTask();
            return new ValueTask<bool>(_pending);
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            if (_pending is { IsCompleted: false } pending)
            {
                try { await pending; } catch (OperationCanceledException) { }
            }
            await _inner.DisposeAsync();
            _cts.Dispose();
        }
    }
}
