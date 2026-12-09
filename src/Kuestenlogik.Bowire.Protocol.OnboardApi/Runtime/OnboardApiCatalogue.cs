// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Kuestenlogik.Bowire.Models;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>Which side of an interface a message goes to.</summary>
internal enum OnboardApiDirection
{
    /// <summary>Client → service: <c>Cmd</c>, <c>Config</c>, <c>Notify</c>, <c>Request</c>.</summary>
    ToService,

    /// <summary>Service → client: <c>Report</c>, <c>Event</c>, <c>Response</c>, <c>Stream</c>.</summary>
    ToClient,
}

/// <summary>A message of an interface, with the runtime's methods that send and receive it.</summary>
/// <param name="Name">The message name, e.g. <c>ReportAxis</c>.</param>
/// <param name="Direction">The side it goes to, as the runtime declares it.</param>
/// <param name="Parameters">The message's parameters, as the sender (or else the callback) declares them.</param>
/// <param name="BestEffort">Whether it is delivered best-effort (<c>Stream…</c>).</param>
/// <param name="Send">The public method of <c>send()</c>'s result that sends it, if any.</param>
/// <param name="Callback">The public virtual callback that receives it, if any.</param>
internal sealed record OnboardApiMessage(
    string Name, OnboardApiDirection Direction, IReadOnlyList<ParameterInfo> Parameters, bool BestEffort,
    MethodInfo? Send, MethodInfo? Callback);

/// <summary>An onboardapi interface <c>M_{Name}</c> and the runtime types that carry it.</summary>
internal sealed record OnboardApiInterface(
    string Name, IReadOnlyList<OnboardApiMessage> Messages,
    Type? ServiceType, Type? ClientType, Type? ServiceCallbacks, Type? ClientCallbacks);

/// <summary>
/// Reads the runtime's generated public types by the pattern the onboardapi
/// .NET documentation shows: <c>M_{If}_Service</c> / <c>M_{If}_Client</c>
/// with <c>create(int, string, callbacks)</c> and <c>send()</c>, callbacks as
/// public virtual methods of <c>M_{If}_IService</c> / <c>M_{If}_IClient</c>.
/// Public types and members only.
/// </summary>
internal static class OnboardApiCatalogue
{
    private const int MaxDepth = 8;

    /// <summary>The interfaces <paramref name="runtime"/> defines.</summary>
    public static IReadOnlyList<OnboardApiInterface> Read(Assembly runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var types = runtime.GetExportedTypes().Where(t => t.Name.StartsWith("M_", StringComparison.Ordinal)).ToDictionary(t => t.Name, StringComparer.Ordinal);
        var names = types.Keys
            .Select(n => n.EndsWith("_Service", StringComparison.Ordinal) ? n[2..^"_Service".Length]
                : n.EndsWith("_Client", StringComparison.Ordinal) ? n[2..^"_Client".Length] : null)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        var result = new List<OnboardApiInterface>();
        foreach (var name in names)
        {
            var service = types.GetValueOrDefault($"M_{name}_Service");
            var client = types.GetValueOrDefault($"M_{name}_Client");
            var serviceCallbacks = types.GetValueOrDefault($"M_{name}_IService");
            var clientCallbacks = types.GetValueOrDefault($"M_{name}_IClient");
            var messages = new Dictionary<(string, OnboardApiDirection), (MethodInfo? Send, MethodInfo? Callback)>();
            void Add(IEnumerable<MethodInfo> methods, OnboardApiDirection direction, bool isSend)
            {
                foreach (var m in methods)
                {
                    var key = (m.Name, direction);
                    var entry = messages.GetValueOrDefault(key);
                    messages[key] = isSend ? (m, entry.Callback) : (entry.Send, m);
                }
            }
            Add(SendMethods(client), OnboardApiDirection.ToService, isSend: true);
            Add(SendMethods(service), OnboardApiDirection.ToClient, isSend: true);
            Add(CallbackMethods(serviceCallbacks), OnboardApiDirection.ToService, isSend: false);
            Add(CallbackMethods(clientCallbacks), OnboardApiDirection.ToClient, isSend: false);

            result.Add(new OnboardApiInterface(name,
                [.. messages.OrderBy(m => m.Key.Item1, StringComparer.Ordinal).Select(m => new OnboardApiMessage(
                    m.Key.Item1, m.Key.Item2,
                    (m.Value.Send ?? m.Value.Callback)!.GetParameters(),
                    m.Key.Item1.StartsWith("Stream", StringComparison.Ordinal),
                    m.Value.Send, m.Value.Callback))],
                service, client, serviceCallbacks, clientCallbacks));
        }
        return result;
    }

    /// <summary>
    /// The documented message prefixes: client to service <c>Cmd</c>,
    /// <c>Config</c>, <c>Notify</c>, <c>Request</c>; service to client
    /// <c>Report</c>, <c>Event</c>, <c>Response</c>, <c>Stream</c>.
    /// </summary>
    private static readonly string[] s_prefixes = ["Cmd", "Config", "Notify", "Request", "Report", "Event", "Response", "Stream"];

    /// <summary>
    /// Whether <paramref name="method"/> is a message: public, declared by a
    /// type of the runtime itself (an interface may extend another, as
    /// MultiMount extends KinematicChain), and named with a documented
    /// prefix — so <c>Dispose</c>, <c>ToString</c> and the like never are.
    /// </summary>
    internal static bool IsMessage(MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var runtime = method.ReflectedType?.Assembly;
        return method.IsPublic && !method.IsStatic && !method.IsSpecialName && method.ReturnType == typeof(void)
            && method.DeclaringType?.Assembly == runtime
            && s_prefixes.Any(p => method.Name.Length > p.Length && method.Name.StartsWith(p, StringComparison.Ordinal) && char.IsUpper(method.Name[p.Length]));
    }

    /// <summary>The messages of what <c>send()</c> returns on <paramref name="side"/>, inherited ones included.</summary>
    private static IEnumerable<MethodInfo> SendMethods(Type? side)
    {
        var send = side?.GetMethod("send", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
        return send is null
            ? []
            : send.ReturnType.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(IsMessage);
    }

    /// <summary>The overridable messages of a callback class, inherited ones included.</summary>
    internal static IEnumerable<MethodInfo> CallbackMethods(Type? callbacks)
        => callbacks is null
            ? []
            : callbacks.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.IsVirtual && !m.IsFinal && IsMessage(m));

    /// <summary>
    /// The configured endpoints of <paramref name="connection"/> as workbench
    /// services: what the role sends as unary methods with a form, what it
    /// receives as server-streaming methods.
    /// </summary>
    public static List<BowireServiceInfo> ToServices(IReadOnlyList<OnboardApiInterface> catalogue, OnboardApiConnection connection)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(connection);
        var services = new List<BowireServiceInfo>();
        foreach (var endpoint in connection.Endpoints)
        {
            var iface = catalogue.FirstOrDefault(i => string.Equals(i.Name, endpoint.Interface, StringComparison.Ordinal));
            if (iface is null) continue;
            var name = ServiceName(connection, endpoint);
            var sends = endpoint.Role == OnboardApiRole.Client ? OnboardApiDirection.ToService : OnboardApiDirection.ToClient;
            var methods = iface.Messages.Select(m => m.Direction == sends
                    ? new BowireMethodInfo(m.Name, $"{name}/{m.Name}", false, false, Form(m), Empty("Sent"), "Unary")
                    : new BowireMethodInfo(m.Name, $"{name}/{m.Name}", false, true, Empty(m.Name + "Subscription"), Form(m), "ServerStreaming"))
                .ToList();
            services.Add(new BowireServiceInfo(name, "onboardapi", methods)
            {
                Source = "onboardapi",
                Description = $"{iface.Name} as {(endpoint.Role == OnboardApiRole.Client ? "a client" : "the service")}, instance '{endpoint.InstanceName}', domain {connection.DomainId}.",
            });
        }
        return services;
    }

    /// <summary>The workbench name of an endpoint: the interface, marked when Bowire is its service and also its client.</summary>
    public static string ServiceName(OnboardApiConnection connection, OnboardApiEndpointConfig endpoint)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(endpoint);
        var bothRoles = connection.Endpoints.Count(e => string.Equals(e.Interface, endpoint.Interface, StringComparison.Ordinal)) > 1;
        return bothRoles && endpoint.Role == OnboardApiRole.Service ? endpoint.Interface + " (service)" : endpoint.Interface;
    }

    private static BowireMessageInfo Empty(string name) => new(name, name, []);

    private static BowireMessageInfo Form(OnboardApiMessage message)
        => new(message.Name, message.Name, [.. message.Parameters.Select((p, i) => Field(p.Name ?? $"arg{i}", i + 1, p.ParameterType, 0))]);

    private static BowireFieldInfo Field(string name, int number, Type type, int depth)
    {
        var listed = ElementType(type);
        var element = listed ?? type;
        var repeated = listed is not null;
        if (Scalar(element) is { } scalar)
            return new BowireFieldInfo(name, number, scalar, repeated ? "repeated" : "optional", false, repeated, null, null);
        if (element.IsEnum)
        {
            var values = Enum.GetNames(element)
                .Select(n => new BowireEnumValue(n, Convert.ToInt32(Enum.Parse(element, n), System.Globalization.CultureInfo.InvariantCulture)))
                .ToList();
            return new BowireFieldInfo(name, number, "enum", repeated ? "repeated" : "optional", false, repeated, null, values);
        }
        var fields = depth >= MaxDepth
            ? []
            : element.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
                .Select((p, i) => Field(p.Name, i + 1, p.PropertyType, depth + 1))
                .ToList();
        var message = new BowireMessageInfo(element.Name, element.FullName ?? element.Name, fields) { Truncated = depth >= MaxDepth };
        return new BowireFieldInfo(name, number, "message", repeated ? "repeated" : "optional", false, repeated, message, null);
    }

    /// <summary>
    /// The element type of an array or of a list class (the runtime's lists
    /// implement <see cref="IList{T}"/>), or <c>null</c> for anything else.
    /// </summary>
    private static Type? ElementType(Type type)
    {
        if (type.IsArray) return type.GetElementType();
        if (type == typeof(string)) return null;
        return type.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IList<>))?
            .GetGenericArguments()[0];
    }

    private static string? Scalar(Type type) => Type.GetTypeCode(Nullable.GetUnderlyingType(type) ?? type) switch
    {
        TypeCode.Boolean => "bool",
        TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 => "int32",
        TypeCode.UInt32 => "uint32",
        TypeCode.Int64 => "int64",
        TypeCode.UInt64 => "uint64",
        TypeCode.Single => "float",
        TypeCode.Double or TypeCode.Decimal => "double",
        TypeCode.String or TypeCode.Char => "string",
        _ => null,
    };
}
