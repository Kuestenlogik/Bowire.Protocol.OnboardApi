// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests;

/// <summary>
/// The plugin on the user's own runtime, configured from
/// <c>samples/appsettings.twin.json</c>, with the twin running. Opt-in:
/// <c>BOWIRE_ONBOARDAPI_RUNTIME</c> (the runtime's path) and
/// <c>BOWIRE_ONBOARDAPI_TWIN=1</c> must both be set, or each test skips
/// and says which is missing.
/// </summary>
internal sealed class Twin : IAsyncDisposable
{
    public const string Url = "onboardapi://twin";

    private Twin(TimeSpan deadline, int framesWithoutReports, IConfiguration settings)
    {
        Deadline = deadline;
        FramesWithoutReports = framesWithoutReports;
        Settings = settings;
    }

    /// <summary>The <c>TwinTests</c> section of twinsettings.json.</summary>
    public IConfiguration Settings { get; }

    public BowireOnboardApiProtocol Plugin { get; } = new();

    /// <summary>How long a test waits for the twin's answer.</summary>
    public TimeSpan Deadline { get; }

    /// <summary>How many frames the hold-or-zero observation watches.</summary>
    public int FramesWithoutReports { get; }

    /// <summary>The plugin on the configured runtime, or a skip naming what is missing.</summary>
    /// <param name="needsTwin">Whether the test needs the twin running, not only the runtime.</param>
    /// <param name="flies">
    /// Whether the test acts as the drone's pilot: only then do the endpoints Bowire serves (the
    /// HidJoystick) keep the instance names the twin listens to. The runtime refuses a second
    /// service of one name in a process ("Created HidJoystick twice?", #27, #18), so every other
    /// test serves under a name of its own and runs in parallel with the pilots, which take
    /// turns in <see cref="TheDrone"/>.
    /// </param>
    public static async Task<Twin> OpenAsync(bool needsTwin = true, bool flies = false)
    {
        var runtime = Environment.GetEnvironmentVariable("BOWIRE_ONBOARDAPI_RUNTIME");
        var twinRunning = Environment.GetEnvironmentVariable("BOWIRE_ONBOARDAPI_TWIN") == "1";
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(runtime)) missing.Add("BOWIRE_ONBOARDAPI_RUNTIME (the path to your onboardapidotnet package)");
        if (needsTwin && !twinRunning) missing.Add("BOWIRE_ONBOARDAPI_TWIN=1 (with the digital twin running)");
        if (missing.Count > 0) Assert.Skip("Twin tests are opt-in; set " + string.Join(" and ", missing) + ".");

        var sample = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.twin.json")
            .AddJsonFile("twinsettings.json")
            .Build();
        var overrides = new Dictionary<string, string?> { ["Bowire:Plugins:OnboardApi:RuntimePath"] = runtime };
        if (!flies)
        {
            foreach (var (key, name) in ServedInstanceNames(sample))
                overrides[key] = OwnInstanceName(name);
        }
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(sample)
            .AddInMemoryCollection(overrides)
            .Build();
        var twin = new Twin(
            TimeSpan.FromSeconds(configuration.GetValue<int>("TwinTests:DeadlineSeconds")),
            configuration.GetValue<int>("TwinTests:FramesToWatchWithoutReports"),
            configuration.GetSection("TwinTests"));
        try
        {
            twin.Plugin.Initialize(new ServiceCollection().AddSingleton<IConfiguration>(configuration).BuildServiceProvider());
            Assert.True(twin.Plugin.Status is null, twin.Plugin.Status);
            return twin;
        }
        catch
        {
            await twin.DisposeAsync();
            throw;
        }
    }

    /// <summary>The configuration keys and values of the instance names of the endpoints Bowire serves.</summary>
    internal static IEnumerable<(string Key, string Name)> ServedInstanceNames(IConfiguration configuration)
    {
        foreach (var connection in configuration.GetSection("Bowire:Plugins:OnboardApi:Connections").GetChildren())
        {
            foreach (var endpoint in connection.GetSection("Endpoints").GetChildren())
            {
                var name = endpoint["InstanceName"];
                if (string.Equals(endpoint["Role"], "Service", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(name))
                    yield return (endpoint.GetSection("InstanceName").Path, name);
            }
        }
    }

    /// <summary>An instance name no other test in the process uses.</summary>
    internal static string OwnInstanceName(string name) => name + "-test-" + Guid.NewGuid().ToString("N")[..8];

    public OnboardApiEndpoint Endpoint(string service) => Plugin.EndpointFor(Url, service)
        ?? throw new InvalidOperationException($"appsettings.twin.json has no endpoint '{service}'.");

    /// <summary>
    /// The message's JSON with <paramref name="values"/> by position, under
    /// the parameter names the runtime gives them.
    /// </summary>
    public string Json(string service, string message, params object?[] values)
    {
        var endpoint = Endpoint(service);
        var m = endpoint.Sendable(message) ?? throw new InvalidOperationException($"{service} does not send {message}.");
        var obj = new JsonObject();
        for (var i = 0; i < m.Parameters.Count && i < values.Length; i++)
            obj[m.Parameters[i].Name!] = values[i] is JsonNode node ? node : JsonSerializer.SerializeToNode(values[i]);
        return obj.ToJsonString();
    }

    public Task SendAsync(string service, string message, string json, CancellationToken ct)
        => Plugin.InvokeAsync(Url, service, message, [json], false, null, ct);

    /// <summary>A subscription that is registered before this returns.</summary>
    public async Task<Frames> SubscribeAsync(string service, string message, CancellationToken ct)
    {
        var endpoint = Endpoint(service);
        var before = endpoint.SubscriberCount(message);
        var frames = new Frames(token => Plugin.InvokeStreamAsync(Url, service, message, [], false, null, token), ct, $"{service}.{message}");
        await Task.WhenAny(endpoint.SubscriberCountReached(message, before + 1), frames.First).WaitAsync(ct);
        if (frames.First.IsFaulted) await frames.First;
        return frames;
    }

    /// <summary>The parameters of <paramref name="message"/> as the runtime declares them.</summary>
    public static string Describe(OnboardApiMessage message)
        => message.Name + "(" + string.Join(", ", message.Parameters.Select(p => Describe(p.ParameterType, 0) + " " + p.Name)) + ")";

    private static string Describe(Type type, int depth)
    {
        if (type.IsPrimitive || type == typeof(string) || type.IsEnum || depth > 3) return type.Name;
        var element = type.IsArray ? type.GetElementType()
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
        if (element is not null && type != typeof(string)) return type.Name + "<" + Describe(element, depth + 1) + ">";
        var props = type.GetProperties().Where(p => p.CanWrite).Select(p => Describe(p.PropertyType, depth + 1) + " " + p.Name);
        return type.Name + " { " + string.Join(", ", props) + " }";
    }

    public static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

    public ValueTask DisposeAsync() => Plugin.DisposeAsync();
}

/// <summary>Frames of one subscription; disposing cancels the read in flight first.</summary>
internal sealed class Frames : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts;
    private readonly IAsyncEnumerator<string> _inner;
    private Task<bool>? _first;
    private Task<bool> _pending;

    private readonly string _name;

    public Frames(Func<CancellationToken, IAsyncEnumerable<string>> open, CancellationToken ct, string name = "the stream")
    {
        _name = name;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _inner = open(_cts.Token).GetAsyncEnumerator(_cts.Token);
        _first = _inner.MoveNextAsync().AsTask();
        _pending = _first;
        First = _first;
    }

    public Task<bool> First { get; }

    /// <summary>The next frame as JSON, or a failure when <paramref name="deadline"/> passes first.</summary>
    public async Task<JsonElement> NextAsync(TimeSpan deadline)
    {
        _pending = Interlocked.Exchange(ref _first, null) ?? _inner.MoveNextAsync().AsTask();
        bool more;
        try
        {
            more = await _pending.WaitAsync(deadline);
        }
        catch (TimeoutException)
        {
            // The twin's README documents what it receives, not what it
            // reports: a missing report is a finding, named as such.
            Assert.Fail($"No {_name} frame within {deadline.TotalSeconds:0} s. Does the twin report it, and is it on the same domain?");
            throw;
        }
        Assert.True(more, $"{_name} ended.");
        using var doc = JsonDocument.Parse(_inner.Current);
        return doc.RootElement.Clone();
    }

    /// <summary>
    /// The next frame, or <c>null</c> when none arrives within
    /// <paramref name="quiet"/>: for observing that the twin went silent.
    /// The read in flight is kept for the next call.
    /// </summary>
    public async Task<JsonElement?> TryNextAsync(TimeSpan quiet)
    {
        _pending = Interlocked.Exchange(ref _first, null) ?? _inner.MoveNextAsync().AsTask();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var silence = Task.Delay(quiet, timer.Token);
        if (await Task.WhenAny(_pending, silence) != _pending)
        {
            _first = _pending;
            return null;
        }
        await timer.CancelAsync();
        Assert.True(await _pending, $"{_name} ended.");
        using var doc = JsonDocument.Parse(_inner.Current);
        return doc.RootElement.Clone();
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        try { await _pending; } catch (OperationCanceledException) { }
        await _inner.DisposeAsync();
        _cts.Dispose();
    }
}
