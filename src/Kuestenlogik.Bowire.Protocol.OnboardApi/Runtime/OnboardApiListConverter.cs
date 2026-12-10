// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>
/// The runtime's message lists (<c>M_{If}_…ListType</c>): enumerable, with a
/// parameterless constructor and <c>Add(T)</c>, but neither <see cref="IList{T}"/>
/// nor <see cref="ICollection{T}"/>, which System.Text.Json needs to fill a
/// collection. Read from and written as a JSON array.
/// </summary>
internal sealed class OnboardApiListConverter : JsonConverterFactory
{
    /// <summary>
    /// The element type of a list class of the runtime: an <see cref="IList{T}"/>
    /// (its <c>std_vector_*</c> types) or an enumerable that can be filled
    /// through <c>Add(T)</c> (its message lists); <c>null</c> for anything else.
    /// </summary>
    public static Type? ElementType(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.IsArray) return type.GetElementType();
        if (type == typeof(string)) return null;
        if (Generic(type, typeof(IList<>)) is { } listed) return listed;
        return Fillable(type) is { } element ? element : null;
    }

    public override bool CanConvert(Type typeToConvert) => Fillable(typeToConvert) is not null;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var element = Fillable(typeToConvert)!;
        return (JsonConverter)Activator.CreateInstance(typeof(ListConverter<,>).MakeGenericType(typeToConvert, element))!;
    }

    /// <summary>The element type of an enumerable that is no collection but has <c>new()</c> and <c>Add(T)</c>.</summary>
    private static Type? Fillable(Type type)
    {
        if (type.IsArray || type == typeof(string) || type.IsAbstract || type.IsInterface) return null;
        if (Generic(type, typeof(ICollection<>)) is not null) return null;
        if (Generic(type, typeof(IEnumerable<>)) is not { } element) return null;
        // A map enumerates its pairs; it is not a repeated field.
        if (element.IsGenericType && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)) return null;
        if (type.GetConstructor(Type.EmptyTypes) is null) return null;
        return type.GetMethod("Add", BindingFlags.Public | BindingFlags.Instance, [element]) is null ? null : element;
    }

    private static Type? Generic(Type type, Type definition)
        => type.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == definition)?
            .GetGenericArguments()[0];

    private sealed class ListConverter<TList, TItem> : JsonConverter<TList>
        where TList : IEnumerable<TItem>, new()
    {
        private readonly Action<TList, TItem> _add = typeof(TList)
            .GetMethod("Add", BindingFlags.Public | BindingFlags.Instance, [typeof(TItem)])!
            .CreateDelegate<Action<TList, TItem>>();

        public override TList? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return default;
            if (reader.TokenType != JsonTokenType.StartArray)
                throw new JsonException($"Expected a JSON array for {typeof(TList).Name}.");
            var list = new TList();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                _add(list, JsonSerializer.Deserialize<TItem>(ref reader, options)!);
            return list;
        }

        public override void Write(Utf8JsonWriter writer, TList value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var item in value) JsonSerializer.Serialize(writer, item, options);
            writer.WriteEndArray();
        }
    }
}
