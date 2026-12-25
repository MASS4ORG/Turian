namespace Gaya.TextEditor.Protocol;

/// <summary>Writes and reads message payloads through a source-generated context: raw <see cref="JsonElement"/> and
/// <see cref="JsonNode"/> values pass through untouched, every other type must be registered in the context.</summary>
static class JsonPayload
{
    /// <summary>A JSON <c>null</c> element, what a handler reads where a message has no parameters.</summary>
    public static readonly JsonElement Null = JsonDocument.Parse("null"u8.ToArray()).RootElement;

    /// <summary>An empty JSON object element, what a response without a body reads as.</summary>
    public static readonly JsonElement EmptyObject = JsonDocument.Parse("{}"u8.ToArray()).RootElement;

    /// <summary>The string member of an object, or null when it is absent, not a string, or the holder is no object.</summary>
    public static string? Text(JsonElement holder, string name) =>
        holder.ValueKind == JsonValueKind.Object && holder.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>The whole-number member of an object, or null when it is absent or not a number that fits.</summary>
    public static int? Int(JsonElement holder, string name) =>
        holder.ValueKind == JsonValueKind.Object && holder.TryGetProperty(name, out var value) && value.TryGetInt32(out var number)
            ? number
            : null;

    /// <summary>A copy of a member of an object that outlives its document, or null when it is absent or the holder is no object.</summary>
    public static JsonElement? Find(JsonElement holder, string name) =>
        holder.ValueKind == JsonValueKind.Object && holder.TryGetProperty(name, out var value) ? value.Clone() : null;

    public static JsonTypeInfo TypeInfo(JsonSerializerContext context, Type type) =>
        context.GetTypeInfo(type)
        ?? throw new InvalidOperationException($"{type.Name} is not registered in {context.GetType().Name}");

    public static void Write(Utf8JsonWriter writer, object? value, JsonSerializerContext context)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonElement element:
                element.WriteTo(writer);
                break;
            case JsonNode node:
                node.WriteTo(writer);
                break;
            default:
                JsonSerializer.Serialize(writer, value, TypeInfo(context, value.GetType()));
                break;
        }
    }

    public static T Read<T>(JsonElement element, JsonSerializerContext context)
    {
        if (typeof(T) == typeof(JsonElement))
        {
            return (T)(object)element;
        }
        if (typeof(T) == typeof(JsonNode))
        {
            return (T)(object?)JsonNode.Parse(element.GetRawText())!;
        }
        return element.Deserialize((JsonTypeInfo<T>)TypeInfo(context, typeof(T)))!;
    }
}
