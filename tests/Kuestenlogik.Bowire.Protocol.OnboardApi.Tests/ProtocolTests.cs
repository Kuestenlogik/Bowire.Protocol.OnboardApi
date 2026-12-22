// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Text.Json;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Kuestenlogik.Bowire.Invocation;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>
/// The plugin end to end on the fake runtime: discovery, sends by hand with
/// the send guard and the audit log, incoming messages as streams, channels.
/// </summary>
public sealed class ProtocolTests : IAsyncDisposable
{
    private const string Url = "onboardapi://lab";
    private readonly string _name = Guid.NewGuid().ToString("N");
    private readonly RecordingLogger _log = new();
    private readonly List<BowireOnboardApiProtocol> _plugins = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var plugin in _plugins) await plugin.DisposeAsync();
        _log.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private BowireOnboardApiProtocol Plugin(bool allowSend = true, string? runtimePath = null,
        Dictionary<string, string?>? extra = null, TimeProvider? time = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Bowire:Plugins:OnboardApi:RuntimePath"] = runtimePath ?? RuntimeLoaderTests.FakeFolder,
            ["Bowire:Plugins:OnboardApi:Connections:0:Name"] = "lab",
            ["Bowire:Plugins:OnboardApi:Connections:0:DomainId"] = "9",
            ["Bowire:Plugins:OnboardApi:Connections:0:AllowSend"] = allowSend ? "true" : "false",
        };
        var endpoints = new (string If, string Role)[] { ("FakeStick", "Client"), ("FakeStick", "Service"), ("FakeCamera", "Client"), ("FakeCamera", "Service") };
        for (var i = 0; i < endpoints.Length; i++)
        {
            values[$"Bowire:Plugins:OnboardApi:Connections:0:Endpoints:{i}:Interface"] = endpoints[i].If;
            values[$"Bowire:Plugins:OnboardApi:Connections:0:Endpoints:{i}:InstanceName"] = _name;
            values[$"Bowire:Plugins:OnboardApi:Connections:0:Endpoints:{i}:Role"] = endpoints[i].Role;
        }
        foreach (var (key, value) in extra ?? []) values[key] = value;
        var collection = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build())
            .AddLogging(b => b.AddProvider(_log));
        if (time is not null) collection.AddSingleton(time);
        var services = collection.BuildServiceProvider();
        var plugin = new BowireOnboardApiProtocol();
        plugin.Initialize(services);
        _plugins.Add(plugin);
        return plugin;
    }

    /// <summary>
    /// A stream of <paramref name="method"/> whose subscription is registered
    /// before this returns; disposing it cancels the read in flight first.
    /// </summary>
    private static async Task<Subscription> Stream(BowireOnboardApiProtocol plugin, string service, string method)
    {
        var endpoint = plugin.EndpointFor(Url, service)!;
        var before = endpoint.SubscriberCount(method);
        var subscription = new Subscription(ct => plugin.InvokeStreamAsync(Url, service, method, [], false, null, ct));
        await Task.WhenAny(endpoint.SubscriberCountReached(method, before + 1), subscription.First).WaitAsync(Ct);
        if (subscription.First.IsFaulted) await subscription.First; // a refused subscription fails the test, never hangs it
        return subscription;
    }

    private static JsonElement Json(string frame)
    {
        using var doc = JsonDocument.Parse(frame);
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task Discover_ListsTheConfiguredEndpoints()
    {
        var services = await Plugin().DiscoverAsync(Url, false, Ct);

        Assert.Equal(["FakeStick", "FakeStick (service)", "FakeCamera", "FakeCamera (service)"], services.Select(s => s.Name));
    }

    [Fact]
    public async Task Invoke_ReportAxisAsStickService_ReachesAClient()
    {
        var plugin = Plugin();
        await using var frames = await Stream(plugin, "FakeStick", "ReportAxis");

        var result = await plugin.InvokeAsync(Url, "FakeStick (service)", "ReportAxis",
            ["""{ "Axis": { "KeyAxisIndex": 0, "Value": 0.5 } }"""], false, null, Ct);

        Assert.Equal("OK", result.Status);
        Assert.True(await frames.MoveNextAsync());
        Assert.Equal(0.5, Json(frames.Current).GetProperty("Axis").GetProperty("Value").GetDouble());
    }

    // Review Focus 2: with AllowSend off nothing reaches the runtime.
    [Fact]
    public async Task Invoke_WithAllowSendOff_IsRefusedAndNothingIsSent()
    {
        var plugin = Plugin(allowSend: false);
        await using var frames = await Stream(plugin, "FakeStick", "ReportAxis");

        var refused = await Assert.ThrowsAsync<BowireInvocationException>(() => plugin.InvokeAsync(Url, "FakeStick (service)", "ReportAxis",
            ["""{ "Axis": { "KeyAxisIndex": 0, "Value": 0.9 } }"""], false, null, Ct));
        Assert.Equal(BowireInvocationFailure.Refused, refused.Failure);
        Assert.Contains("Bowire:Plugins:OnboardApi:Connections:0:AllowSend", refused.Message, StringComparison.Ordinal);
        Assert.Equal("Bowire:Plugins:OnboardApi:Connections:0:AllowSend", refused.Details["setting"]);

        // A marker sent past the guard is the first thing the client sees.
        var marker = Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime.OnboardApiMessageCodec.ToArguments(
            plugin.EndpointFor(Url, "FakeStick (service)")!.Sendable("ReportAxis")!, """{ "Axis": { "KeyAxisIndex": 3, "Value": 0 } }""");
        await plugin.EndpointFor(Url, "FakeStick (service)")!.SendAsync("ReportAxis", marker);
        Assert.True(await frames.MoveNextAsync());
        Assert.Equal(3, Json(frames.Current).GetProperty("Axis").GetProperty("KeyAxisIndex").GetInt32());
    }

    [Fact]
    public async Task Invoke_AMessageTheRoleCannotSend_NamesTheRole()
    {
        var refused = await Assert.ThrowsAsync<BowireInvocationException>(() => Plugin().InvokeAsync(Url, "FakeStick", "ReportAxis",
            ["""{ "Axis": { "KeyAxisIndex": 0, "Value": 0.5 } }"""], false, null, Ct));

        Assert.Equal(BowireInvocationFailure.Refused, refused.Failure);
        Assert.Contains("Role Service", refused.Message, StringComparison.Ordinal);
        Assert.Equal("Service", refused.Details["role"]);
    }

    // Review Focus 3: bad JSON is the user's input, InvalidInput naming the field (#9).
    [Fact]
    public async Task Invoke_BadJson_IsInvalidInputNamingTheField()
    {
        var refused = await Assert.ThrowsAsync<BowireInvocationException>(() => Plugin().InvokeAsync(Url, "FakeStick (service)", "ReportAxis",
            ["""{ "Axis": { "KeyAxisIndex": 0, "Value": "fast" } }"""], false, null, Ct));

        Assert.Equal(BowireInvocationFailure.InvalidInput, refused.Failure);
        Assert.Contains("Axis.Value", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invoke_AnUnknownServiceOrConnection_IsRefusedByName()
    {
        var plugin = Plugin();

        var noService = await Assert.ThrowsAsync<BowireInvocationException>(() => plugin.InvokeAsync(Url, "Gimbal", "CmdX", ["{}"], false, null, Ct));
        Assert.Equal(BowireInvocationFailure.InvalidInput, noService.Failure);
        Assert.Contains("Gimbal", noService.Message, StringComparison.Ordinal);
        var noConnection = await Assert.ThrowsAsync<BowireInvocationException>(() => plugin.InvokeAsync("onboardapi://elsewhere", "FakeStick", "CmdCalibrate", ["{}"], false, null, Ct));
        Assert.Equal(BowireInvocationFailure.InvalidInput, noConnection.Failure);
        Assert.Contains("elsewhere", noConnection.Message, StringComparison.Ordinal);
        var noMessage = await Assert.ThrowsAsync<BowireInvocationException>(() => plugin.InvokeAsync(Url, "FakeStick", "CmdNothing", ["{}"], false, null, Ct));
        Assert.Equal(BowireInvocationFailure.InvalidInput, noMessage.Failure);
    }

    [Fact]
    public async Task InvokeStream_ReportZoomLevel_StreamsWhatTheServiceReports()
    {
        var plugin = Plugin();
        await using var frames = await Stream(plugin, "FakeCamera", "ReportZoomLevel");

        await plugin.InvokeAsync(Url, "FakeCamera (service)", "ReportZoomLevel", ["""{ "Level": { "Level": 4 }, "IsRemoved": false }"""], false, null, Ct);

        Assert.True(await frames.MoveNextAsync());
        Assert.Equal(4, Json(frames.Current).GetProperty("Level").GetProperty("Level").GetInt32());
    }

    [Fact]
    public async Task Channel_SendsTwice_BothArrive()
    {
        var plugin = Plugin();
        await using var frames = await Stream(plugin, "FakeCamera (service)", "ConfigZoomLevel");

        await using var channel = (await plugin.OpenChannelAsync(Url, "FakeCamera", "ConfigZoomLevel", false, null, Ct))!;
        Assert.True(await channel.SendAsync("""{ "Level": { "Level": 1 } }""", Ct));
        Assert.True(await channel.SendAsync("""{ "Level": { "Level": 2 } }""", Ct));
        await channel.CloseAsync(Ct);

        var seen = new List<int>();
        while (seen.Count < 2 && await frames.MoveNextAsync()) seen.Add(Json(frames.Current).GetProperty("Level").GetProperty("Level").GetInt32());
        Assert.Equal([1, 2], seen.Order());
        Assert.Equal(2, channel.SentCount);
    }

    // #9: a message the plugin cannot read is InvalidInput, which Bowire's
    // channel answers with sendRejected; the channel itself goes on.
    [Fact]
    public async Task Channel_AnUnreadableMessage_IsInvalidInput_AndTheNextOneArrives()
    {
        var plugin = Plugin();
        await using var frames = await Stream(plugin, "FakeCamera (service)", "ConfigZoomLevel");
        await using var channel = (await plugin.OpenChannelAsync(Url, "FakeCamera", "ConfigZoomLevel", false, null, Ct))!;

        var refused = await Assert.ThrowsAsync<BowireInvocationException>(() => channel.SendAsync("""{ "Level": { "Level": "high" } }""", Ct));
        Assert.Equal(BowireInvocationFailure.InvalidInput, refused.Failure);
        Assert.True(await channel.SendAsync("""{ "Level": { "Level": 4 } }""", Ct));

        Assert.True(await frames.MoveNextAsync());
        Assert.Equal(4, Json(frames.Current).GetProperty("Level").GetProperty("Level").GetInt32());
        Assert.Equal(1, channel.SentCount);
    }

    [Fact]
    public async Task Send_IsLoggedWithoutThePayload()
    {
        await Plugin().InvokeAsync(Url, "FakeStick (service)", "ReportAxis",
            ["""{ "Axis": { "KeyAxisIndex": 0, "Value": 0.123456 } }"""], false, null, Ct);

        var entry = Assert.Single(_log.Entries, e => e.EventId == 4100);
        Assert.Contains("ReportAxis", entry.Text, StringComparison.Ordinal);
        Assert.Contains("lab", entry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("0.123456", entry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(entry.State, kv => kv.Value?.ToString()?.Contains("0.123456", StringComparison.Ordinal) == true);
    }

    /// <summary>#10: a refused attempt writes an audit line too, with the reason and never the payload.</summary>
    [Fact]
    public async Task Invoke_Refused_IsAuditedWithItsReasonAndWithoutThePayload()
    {
        var plugin = Plugin(allowSend: false);

        await Assert.ThrowsAsync<BowireInvocationException>(() => plugin.InvokeAsync(Url, "FakeStick (service)", "ReportAxis",
            ["""{ "Axis": { "KeyAxisIndex": 0, "Value": 0.654321 } }"""], false, null, Ct));

        var entry = Assert.Single(_log.Entries, e => e.EventId == 4105);
        Assert.Contains("ReportAxis", entry.Text, StringComparison.Ordinal);
        Assert.Contains("lab", entry.Text, StringComparison.Ordinal);
        Assert.Contains("AllowSend", entry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("0.654321", entry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(_log.Entries, e => e.EventId == 4100);
    }

    /// <summary>#10: an attempt the codec cannot read is audited as not sent.</summary>
    [Fact]
    public async Task Invoke_AnUnreadableMessage_IsAuditedAsNotSent()
    {
        var plugin = Plugin();

        await Assert.ThrowsAsync<BowireInvocationException>(() => plugin.InvokeAsync(Url, "FakeStick (service)", "ReportAxis",
            ["""{ "Axis": { "KeyAxisIndex": "zero" } }"""], false, null, Ct));

        var entry = Assert.Single(_log.Entries, e => e.EventId == 4105);
        Assert.Contains("KeyAxisIndex", entry.Text, StringComparison.Ordinal);
    }

    /// <summary>#10: a runtime that does not load names the setting and is logged.</summary>
    [Fact]
    public async Task Initialize_ARuntimeThatDoesNotLoad_NamesTheSettingAndIsLogged()
    {
        var empty = Directory.CreateTempSubdirectory("onboardapi-broken-").FullName;
        try
        {
            var plugin = Plugin(runtimePath: empty);

            Assert.Contains("Bowire:Plugins:OnboardApi:RuntimePath", plugin.Status, StringComparison.Ordinal);
            var entry = Assert.Single(_log.Entries, e => e.EventId == 4106);
            Assert.Contains(empty, entry.Text, StringComparison.Ordinal);
            Assert.Contains("lib/netstandard2.1/onboardapidotnet.dll", entry.Text, StringComparison.Ordinal);
            await Task.CompletedTask;
        }
        finally
        {
            Directory.Delete(empty, recursive: true);
        }
    }

    /// <summary>
    /// #19: a fresh stream leaves out samples taken before the subscription until the first
    /// current one. The fake's ReportAxis has no timestamp, so its Value stands in for seconds
    /// since the epoch here; the subscription opens at 100 s.
    /// </summary>
    [Fact]
    public async Task InvokeStream_AFreshStream_StartsWithTheFirstCurrentSample()
    {
        const string E = "Bowire:Plugins:OnboardApi:Connections:0:Endpoints:0:FreshStreams:0";
        var plugin = Plugin(extra: new()
        {
            [$"{E}:Message"] = "ReportAxis",
            [$"{E}:TimestampPath"] = "Axis.Value",
            [$"{E}:ToleranceMs"] = "1000",
        }, time: new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UnixEpoch.AddSeconds(100)));
        await using var frames = await Stream(plugin, "FakeStick", "ReportAxis");

        foreach (var (index, value) in new[] { (0, 50.0), (1, 98.5), (2, 99.5), (3, 10.0) })
        {
            await plugin.InvokeAsync(Url, "FakeStick (service)", "ReportAxis",
                [string.Create(System.Globalization.CultureInfo.InvariantCulture, $$"""{ "Axis": { "KeyAxisIndex": {{index}}, "Value": {{value}} } }""")],
                false, null, Ct);
        }

        // 50 and 98.5 were taken before the subscription (less the second of tolerance); 99.5 is current,
        // and from then on everything passes, also the older 10.
        Assert.True(await frames.MoveNextAsync());
        Assert.Equal(2, Json(frames.Current).GetProperty("Axis").GetProperty("KeyAxisIndex").GetInt32());
        Assert.True(await frames.MoveNextAsync());
        Assert.Equal(3, Json(frames.Current).GetProperty("Axis").GetProperty("KeyAxisIndex").GetInt32());
    }

    // Review Focus 1: a broken runtime path leaves the plugin quiet and explained.
    [Fact]
    public async Task Discover_RuntimeMissingOrBroken_NoExceptionReachesTheCaller()
    {
        var empty = Directory.CreateTempSubdirectory("onboardapi-broken-").FullName;
        try
        {
            var plugin = Plugin(runtimePath: empty);

            Assert.Empty(await plugin.DiscoverAsync(Url, false, Ct));
            Assert.Contains("lib/netstandard2.1/onboardapidotnet.dll", plugin.Status, StringComparison.Ordinal);
            var refused = await Assert.ThrowsAsync<BowireInvocationException>(() => plugin.InvokeAsync(Url, "FakeStick (service)", "ReportAxis", ["{}"], false, null, Ct));
            Assert.Equal(BowireInvocationFailure.Refused, refused.Failure);
            Assert.Contains("lib/netstandard2.1/onboardapidotnet.dll", refused.Message, StringComparison.Ordinal);
            Assert.Equal("Bowire:Plugins:OnboardApi:RuntimePath", refused.Details["setting"]);
        }
        finally
        {
            Directory.Delete(empty, recursive: true);
        }
    }

    private sealed class Subscription : IAsyncEnumerator<string>
    {
        private readonly CancellationTokenSource _cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        private readonly IAsyncEnumerator<string> _inner;
        private Task<bool>? _first;

        /// <summary>The first read, started at construction.</summary>
        public Task<bool> First { get; private set; } = Task.FromResult(false);
        private Task<bool> _pending;

        public Subscription(Func<CancellationToken, IAsyncEnumerable<string>> open)
        {
            _inner = open(_cts.Token).GetAsyncEnumerator(_cts.Token);
            _first = _inner.MoveNextAsync().AsTask();
            First = _first;
            _pending = _first;
        }

        public string Current => _inner.Current;

        public ValueTask<bool> MoveNextAsync()
        {
            _pending = Interlocked.Exchange(ref _first, null) ?? _inner.MoveNextAsync().AsTask();
            return new ValueTask<bool>(_pending);
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            try { await _pending; } catch (OperationCanceledException) { }
            await _inner.DisposeAsync();
            _cts.Dispose();
        }
    }

    private sealed class RecordingLogger : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<(int EventId, string Text, IReadOnlyList<KeyValuePair<string, object?>> State)> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((eventId.Id, formatter(state, exception),
                state as IReadOnlyList<KeyValuePair<string, object?>> ?? []));
    }
}
