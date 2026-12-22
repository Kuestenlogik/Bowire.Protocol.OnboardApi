// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Kuestenlogik.Bowire.Control;
using Kuestenlogik.Bowire.Invocation;
using Kuestenlogik.Bowire.Models;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;
using Kuestenlogik.Bowire.Security;
using Kuestenlogik.Bowire.Semantics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi;

/// <summary>
/// The onboardapi protocol: the interfaces of a DDS domain as services, their
/// messages sent by hand and received as streams. It runs on the user's own
/// onboardapi .NET runtime (<c>Bowire:Plugins:OnboardApi:RuntimePath</c>),
/// which Bowire does not ship. A connection is reached as
/// <c>onboardapi://{connection name}</c>.
/// </summary>
public sealed partial class BowireOnboardApiProtocol : IBowireProtocol, IBowireSecurityChecks, IBowireControlPresets, IBowireSchemaHints, IAsyncDisposable, IDisposable
{
    /// <summary>The scheme of a connection's server URL.</summary>
    public const string Scheme = "onboardapi";

    private OnboardApiOptions _options = new(null, []);
    private IReadOnlyList<BowireControlPreset> _presets = [];
    private List<string> _presetProblems = [];
    private OnboardApiEndpoints? _endpoints;
    private ILogger _logger = NullLogger.Instance;

    /// <inheritdoc />
    public string Name => "onboardapi";

    /// <inheritdoc />
    public string Id => "onboardapi";

    /// <inheritdoc />
    public string IconSvg => """<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="3"/><path d="M12 2v4M12 18v4M2 12h4M18 12h4"/></svg>""";

    /// <inheritdoc />
    public string Description => string.Join(" ", new[] { Status ?? "onboardapi interfaces on a DDS domain, through your own onboardapi runtime." }
        .Concat(_options.Problems).Concat(_presetProblems));

    /// <inheritdoc />
    public bool InvokeNeedsDiscovery => false;

    /// <summary>The loaded runtime, or <c>null</c>.</summary>
    internal System.Reflection.Assembly? RuntimeAssembly { get; private set; }

    /// <summary>What keeps the plugin from offering anything, or <c>null</c> when it is ready.</summary>
    public string? Status { get; private set; }

    /// <inheritdoc />
    public void Initialize(IServiceProvider? serviceProvider)
    {
        _logger = (serviceProvider?.GetService(typeof(ILoggerFactory)) as ILoggerFactory)?.CreateLogger("Kuestenlogik.Bowire.Protocol.OnboardApi")
            ?? NullLogger.Instance;
        _time = serviceProvider?.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System;
        var configuration = serviceProvider?.GetService(typeof(IConfiguration)) as IConfiguration;
        _options = configuration is null
            ? new OnboardApiOptions(null, [])
            : OnboardApiOptions.Bind(configuration.GetSection(OnboardApiOptions.SectionName));
        foreach (var problem in _options.Problems) LogConfigurationProblem(_logger, problem);
        LoadRuntime();
        if (configuration is null) return;
        // After the runtime: a preset's bindings and feeds are checked against what the connections offer.
        var problems = new List<string>();
        _presets = OnboardApiControlPresets.Bind(configuration.GetSection(OnboardApiOptions.SectionName), problems, Offers());
        _presetProblems = problems;
        foreach (var problem in problems) LogConfigurationProblem(_logger, problem);
    }

    /// <summary>Loads the configured runtime and its catalogue; <see cref="Status"/> says why not.</summary>
    private void LoadRuntime()
    {
        if (_options.RuntimePath is null)
        {
            Status = $"No onboardapi runtime configured. Download the onboardapidotnet package from the onboardapi releases, accept its licence, and set {OnboardApiOptions.SectionName}:RuntimePath to the .nupkg or its extracted folder.";
            return;
        }
        try
        {
            var runtime = OnboardApiRuntimeLoader.TryLoad(_options.RuntimePath, out var problem);
            if (runtime is null)
            {
                Status = $"{problem} Set {OnboardApiOptions.SectionName}:RuntimePath to the onboardapidotnet .nupkg or its extracted folder.";
                LogRuntimeNotLoaded(_logger, _options.RuntimePath, Status);
                return;
            }
            _endpoints = new OnboardApiEndpoints(OnboardApiCatalogue.Read(runtime.Assembly));
            RuntimeAssembly = runtime.Assembly;
            Status = null;
            LogRuntimeLoaded(_logger, runtime.Version, runtime.Folder);
            OpenDiscovery(runtime.Assembly);
        }
#pragma warning disable CA1031 // Do not catch general exception types — a broken runtime must not take the host down.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"The onboardapi runtime at '{_options.RuntimePath}' ({OnboardApiOptions.SectionName}:RuntimePath) could not be loaded: {ex.Message}";
            LogRuntimeNotLoaded(_logger, _options.RuntimePath, Status, ex);
        }
    }

    /// <inheritdoc />
    public Task<List<BowireServiceInfo>> DiscoverAsync(string serverUrl, bool showInternalServices, CancellationToken ct = default)
    {
        var connection = ConnectionFor(serverUrl);
        if (connection is null || _endpoints is null) return Task.FromResult(new List<BowireServiceInfo>());
        var services = OnboardApiCatalogue.ToServices(_endpoints.Catalogue, connection);
        foreach (var service in services) service.OriginUrl = serverUrl;
        return Task.FromResult(services);
    }

    /// <inheritdoc />
    public async Task<InvokeResult> InvokeAsync(string serverUrl, string service, string method, List<string> jsonMessages,
        bool showInternalServices, Dictionary<string, string>? metadata = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(jsonMessages);
        var clock = Stopwatch.StartNew();
        var (connection, config) = Resolve(serverUrl, service);
        var message = ((IBowireProtocol)this).ResolveMethodName(service, method);
        await SendAsync(connection, config, message, jsonMessages.Count == 0 ? "{}" : jsonMessages[0]).ConfigureAwait(false);
        return new InvokeResult("{}", clock.ElapsedMilliseconds, "OK", []);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> InvokeStreamAsync(string serverUrl, string service, string method, List<string> jsonMessages,
        bool showInternalServices, Dictionary<string, string>? metadata = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var (connection, config) = Resolve(serverUrl, service);
        var message = ((IBowireProtocol)this).ResolveMethodName(service, method);
        // #19: a stream configured as fresh starts with a current sample, not a replayed old one.
        var fresh = config.FreshStream(message) is { } setting ? new OnboardApiFreshness(setting, _time.GetUtcNow()) : null;
        await foreach (var frame in _endpoints!.Get(connection, config).Subscribe(message, ct).ConfigureAwait(false))
        {
            if (fresh is null || fresh.Passes(frame)) yield return frame;
        }
    }

    /// <inheritdoc />
    public Task<IBowireChannel?> OpenChannelAsync(string serverUrl, string service, string method,
        bool showInternalServices, Dictionary<string, string>? metadata = null, CancellationToken ct = default)
    {
        var (connection, config) = Resolve(serverUrl, service);
        var message = ((IBowireProtocol)this).ResolveMethodName(service, method);
        CheckSendable(connection, config, message);
        return Task.FromResult<IBowireChannel?>(new SendChannel(json => SendAsync(connection, config, message, json)));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<BowireSecurityCheckResult>> RunSecurityChecksAsync(BowireSecurityCheckContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connection = ConnectionFor(context.Target);
        return Task.FromResult(connection is null ? [] : OnboardApiSecurityChecks.For(connection));
    }

    /// <inheritdoc />
    public IReadOnlyList<BowireControlPreset> GetControlPresets() => _presets;

    /// <summary>Every value field a preset binds on this method is a control axis; the presets say which.</summary>
    public IEnumerable<Annotation> GetSchemaHints(string serviceId, string methodId) => _presets
        .SelectMany(p => p.Bindings)
        .Where(b => b.Service == serviceId && b.Method == methodId)
        .Select(b => "$." + b.ValuePath)
        .Distinct(StringComparer.Ordinal)
        .Select(path => new Annotation(new AnnotationKey(serviceId, methodId, AnnotationKey.Wildcard, path), BuiltInSemanticTags.ControlAxis, AnnotationSource.Plugin))
        .ToList();

    /// <summary>Whether a configured connection offers a service's method; null while no runtime is loaded.</summary>
    private Func<string, string, bool>? Offers()
    {
        if (_endpoints is null) return null;
        var offered = _options.Connections
            .SelectMany(c => OnboardApiCatalogue.ToServices(_endpoints.Catalogue, c))
            .SelectMany(s => s.Methods.Select(m => (s.Name, m.Name)))
            .ToHashSet();
        return (service, method) => offered.Contains((service, method));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _endpoints?.Dispose();
        Discovery?.Dispose();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_endpoints is not null) await _endpoints.DisposeAsync().ConfigureAwait(false);
        Discovery?.Dispose();
    }

    /// <summary>The configured connection <paramref name="serverUrl"/> names, or <c>null</c>.</summary>
    internal OnboardApiConnection? ConnectionFor(string serverUrl)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return _options.Connections.FirstOrDefault(c => string.Equals(c.Name, uri.Host, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The endpoint behind workbench service <paramref name="service"/>, or <c>null</c>.</summary>
    internal OnboardApiEndpoint? EndpointFor(string serverUrl, string service)
    {
        var connection = ConnectionFor(serverUrl);
        var config = connection?.Endpoints.FirstOrDefault(e => OnboardApiCatalogue.ServiceName(connection, e) == service);
        return connection is null || config is null || _endpoints is null ? null : _endpoints.Get(connection, config);
    }

    /// <summary>The connection and endpoint configuration behind a workbench service; nothing is created yet.</summary>
    private (OnboardApiConnection Connection, OnboardApiEndpointConfig Config) Resolve(string serverUrl, string service)
    {
        if (_endpoints is null)
        {
            throw Refused(Status ?? "The onboardapi runtime is not loaded.", ("setting", $"{OnboardApiOptions.SectionName}:RuntimePath"));
        }
        var connection = ConnectionFor(serverUrl) ?? throw InvalidInput(
            $"No onboardapi connection is configured for '{serverUrl}'. Add one under {OnboardApiOptions.SectionName}:Connections.");
        var config = connection.Endpoints.FirstOrDefault(e => OnboardApiCatalogue.ServiceName(connection, e) == service)
            ?? throw InvalidInput($"Connection '{connection.Name}' has no endpoint '{service}'.", ("connection", connection.Name));
        return (connection, config);
    }

    /// <summary>
    /// Refuses a send from configuration and the catalogue alone, before any
    /// endpoint is created: a refused send never reaches the runtime.
    /// </summary>
    private void CheckSendable(OnboardApiConnection connection, OnboardApiEndpointConfig config, string message)
    {
        if (!connection.AllowSend)
        {
            throw Refused(
                $"Sending is off for connection '{connection.Name}'. Set {connection.ConfigPath}:AllowSend to true to allow it.",
                ("connection", connection.Name), ("setting", $"{connection.ConfigPath}:AllowSend"));
        }
        var iface = _endpoints!.Catalogue.FirstOrDefault(i => string.Equals(i.Name, config.Interface, StringComparison.Ordinal))
            ?? throw Refused($"The onboardapi runtime has no interface '{config.Interface}'.", ("connection", connection.Name));
        var sends = config.Role == OnboardApiRole.Client ? OnboardApiDirection.ToService : OnboardApiDirection.ToClient;
        var candidates = iface.Messages.Where(m => string.Equals(m.Name, message, StringComparison.Ordinal)).ToList();
        if (candidates.Any(m => m.Direction == sends && m.Send is not null)) return;
        var other = config.Role == OnboardApiRole.Client ? OnboardApiRole.Service : OnboardApiRole.Client;
        if (candidates.Count == 0)
        {
            throw InvalidInput($"{iface.Name} has no message '{message}'.", ("connection", connection.Name));
        }
        throw Refused(
            $"'{message}' is sent by {(other == OnboardApiRole.Service ? "the service" : "a client")} of {iface.Name}; configure {iface.Name} with Role {other} to send it.",
            ("connection", connection.Name), ("role", other.ToString()));
    }

    // Typed failures (#9): Bowire maps Refused to FAILED_PRECONDITION and
    // InvalidInput to INVALID_ARGUMENT, and a channel answers either with
    // sendRejected and stays open.
    private static BowireInvocationException Refused(string message, params (string Key, string Value)[] details)
        => new(BowireInvocationFailure.Refused, message, Details(details));

    private static BowireInvocationException InvalidInput(string message, params (string Key, string Value)[] details)
        => new(BowireInvocationFailure.InvalidInput, message, Details(details));

    private static Dictionary<string, string> Details((string Key, string Value)[] details)
        => details.ToDictionary(d => d.Key, d => d.Value, StringComparer.Ordinal);

    private async Task SendAsync(OnboardApiConnection connection, OnboardApiEndpointConfig config, string message, string json)
    {
        try
        {
            await SendCheckedAsync(connection, config, message, json).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // #10: a refused or failed attempt is audited too, never with its payload.
            LogNotSent(_logger, connection.Name, connection.DomainId, config.Interface, message, ex.Message);
            throw;
        }
    }

    private async Task SendCheckedAsync(OnboardApiConnection connection, OnboardApiEndpointConfig config, string message, string json)
    {
        CheckSendable(connection, config, message);
        var endpoint = _endpoints!.Get(connection, config);
        object?[] args;
        try
        {
            args = OnboardApiMessageCodec.ToArguments(endpoint.Sendable(message)!, json);
        }
        catch (ArgumentException ex)
        {
            // The codec names the field; the parameter suffix ArgumentException adds is noise to a user.
            var reason = ex.ParamName is null ? ex.Message : ex.Message.Replace($" (Parameter '{ex.ParamName}')", "", StringComparison.Ordinal);
            throw new BowireInvocationException(BowireInvocationFailure.InvalidInput, reason,
                Details([("connection", connection.Name)]), ex);
        }
        await endpoint.SendAsync(message, args).ConfigureAwait(false);
        // The audit line for every send: what went where, and how much — never the payload.
        var bytes = Encoding.UTF8.GetByteCount(json);
        LogSent(_logger, connection.Name, connection.DomainId, endpoint.Interface, message, bytes);
    }

    [LoggerMessage(EventId = 4100, Level = LogLevel.Information,
        Message = "onboardapi sent {Interface}/{Message} on connection {Connection} (domain {DomainId}), {Bytes} bytes")]
    private static partial void LogSent(ILogger logger, string connection, int domainId, string @interface, string message, int bytes);

    [LoggerMessage(EventId = 4105, Level = LogLevel.Warning,
        Message = "onboardapi did not send {Interface}/{Message} on connection {Connection} (domain {DomainId}): {Reason}")]
    private static partial void LogNotSent(ILogger logger, string connection, int domainId, string @interface, string message, string reason);

    [LoggerMessage(EventId = 4106, Level = LogLevel.Error, Message = "onboardapi runtime at {Path} not loaded: {Problem}")]
    private static partial void LogRuntimeNotLoaded(ILogger logger, string path, string problem, Exception? exception = null);

    [LoggerMessage(EventId = 4102, Level = LogLevel.Warning, Message = "onboardapi configuration: {Problem}")]
    private static partial void LogConfigurationProblem(ILogger logger, string problem);

    [LoggerMessage(EventId = 4101, Level = LogLevel.Information, Message = "onboardapi runtime {Version} loaded from {Folder}")]
    private static partial void LogRuntimeLoaded(ILogger logger, string version, string folder);

    /// <summary>
    /// A channel that sends each message through the same guarded path as a
    /// single send; it has no responses (what comes back is a stream).
    /// </summary>
    private sealed class SendChannel(Func<string, Task> send) : IBowireChannel
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _sent;

        public string Id { get; } = Guid.NewGuid().ToString("N");
        public bool IsClientStreaming => true;
        public bool IsServerStreaming => false;
        public int SentCount => Volatile.Read(ref _sent);
        public bool IsClosed => _closed.Task.IsCompleted;
        public long ElapsedMs => _clock.ElapsedMilliseconds;

        public async Task<bool> SendAsync(string jsonMessage, CancellationToken ct = default)
        {
            if (IsClosed) return false;
            await send(jsonMessage).ConfigureAwait(false);
            Interlocked.Increment(ref _sent);
            return true;
        }

        public Task CloseAsync(CancellationToken ct = default)
        {
            _closed.TrySetResult();
            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<string> ReadResponsesAsync([EnumeratorCancellation] CancellationToken ct = default)
        {
            await _closed.Task.WaitAsync(ct).ConfigureAwait(false);
            yield break;
        }

        public ValueTask DisposeAsync()
        {
            _closed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
}
