namespace Turian.Engine.Core;

/// <summary>The serialization rules that go beyond "public members": opted-in private ones and renamed ones.</summary>
public static class SerializedMembers
{
    const BindingFlags declared = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    // Weak keys, so types of reloaded user assemblies can be collected.
    static readonly ConditionalWeakTable<Type, MemberInfo[]> Included = [];
    static readonly ConditionalWeakTable<Type, (string Old, string Current)[]> Renamed = [];

    /// <summary>The non-public <c>[JsonInclude]</c> members of a type, its base classes' private ones too.</summary>
    public static IReadOnlyList<MemberInfo> NonPublicIncluded(Type type) => Included.GetValue(type, static key =>
    {
        var members = new Dictionary<string, MemberInfo>(StringComparer.Ordinal);
        for (var current = key; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetFields(declared).Cast<MemberInfo>()
                         .Concat(current.GetProperties(declared)))
            {
                if (member.GetCustomAttribute<JsonIncludeAttribute>() is not null)
                {
                    members.TryAdd(member.Name, member);
                }
            }
        }

        return [.. members.Values];
    });

    /// <summary>The field or property saved under a name: a public one, else an included non-public one.</summary>
    public static MemberInfo? Find(Type type, string name)
    {
        ArgumentNullException.ThrowIfNull(type);
        return (MemberInfo?)type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
               ?? (MemberInfo?)type.GetField(name, BindingFlags.Public | BindingFlags.Instance)
               ?? NonPublicIncluded(type).FirstOrDefault(member => member.Name == name);
    }

    /// <summary>
    /// Moves values saved under a <c>[FormerlySerializedAs]</c> name to the member's current name. A value already
    /// saved under the current name wins.
    /// </summary>
    // shortcut: prefab overrides and DataAsset variants keyed by the old name are not moved; add that when one breaks.
    internal static JsonElement ApplyFormerNames(Type type, JsonElement root)
    {
        var renames = Renamed.GetValue(type, static key => [.. FormerNames(key)]);
        if (!renames.Any(rename => root.TryGetProperty(rename.Old, out _)))
        {
            return root;
        }

        var data = JsonObject.Create(root)!;
        foreach (var (old, current) in renames)
        {
            if (data.TryGetPropertyValue(old, out var value))
            {
                data.Remove(old);
                _ = data.TryAdd(current, value);
            }
        }

        using var document = JsonDocument.Parse(data.ToJsonString());
        return document.RootElement.Clone();
    }

    static IEnumerable<(string Old, string Current)> FormerNames(Type type)
    {
        var members = type.GetFields(BindingFlags.Instance | BindingFlags.Public).Cast<MemberInfo>()
            .Concat(type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            .Concat(NonPublicIncluded(type));
        return members.SelectMany(member => member.GetCustomAttributes<FormerlySerializedAsAttribute>()
            .Select(attribute => (attribute.OldName, member.Name)));
    }
}
