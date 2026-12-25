namespace Gaya.Ai;

/// <summary>Reads members of agent messages without ever throwing for a missing or oddly typed one.</summary>
static class Json
{
    public static JsonNode? At(this JsonNode? node, string name) =>
        node is JsonObject members && members.TryGetPropertyValue(name, out var value) ? value : null;

    public static string? Str(this JsonNode? node, string name) =>
        node.At(name) is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static string Text(this JsonNode? node, string name) => node.Str(name) ?? string.Empty;

    public static JsonObject? Obj(this JsonNode? node, string name) => node.At(name) as JsonObject;

    public static IEnumerable<JsonNode> Items(this JsonNode? node, string name) =>
        node.At(name) is JsonArray array ? array.OfType<JsonNode>() : [];

    public static bool Flag(this JsonNode? node, string name) =>
        node.At(name) is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    public static double? Number(this JsonNode? node, string name)
    {
        if (node.At(name) is not JsonValue value || value.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        return double.TryParse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }

    public static long Long(this JsonNode? node, string name) => (long)(node.Number(name) ?? 0d);

    public static decimal? Money(this JsonNode? node, string name) =>
        node.At(name) is JsonValue value && value.GetValueKind() == JsonValueKind.Number
        && decimal.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var money)
            ? money
            : null;

    public static JsonObject? Parse(string line)
    {
        try
        {
            return JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonArray Array(IEnumerable<JsonNode?> items) => new([.. items]);
}
