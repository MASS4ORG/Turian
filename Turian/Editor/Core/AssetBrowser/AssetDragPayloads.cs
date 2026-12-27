namespace Turian.Editor.Core;

/// <summary>Creates the same reference or script payload for tree rows and grid tiles.</summary>
public static class AssetDragPayloads
{
    sealed class CachedBuildAssemblies
    {
        public (int Bricks, IReadOnlyCollection<ReflectionAssembly> Users) Stamp = (-1, []);
        public ReflectionAssembly[] Assemblies = [];
    }

    static readonly ConditionalWeakTable<BuildManager, CachedBuildAssemblies> buildAssemblies = [];

    /// <summary>Creates a payload carrying the selection when the source belongs to it, reading assemblies from <paramref name="build"/>.</summary>
    public static object Create(AssetEntry entry, IReadOnlyList<AssetEntry> selection, BuildManager build)
    {
        ArgumentNullException.ThrowIfNull(build);
        var cache = buildAssemblies.GetOrCreateValue(build);
        var users = build.ActiveUserAssemblies;
        var bricks = BrickAssemblies.Generation;
        if (cache.Stamp.Bricks != bricks || !ReferenceEquals(cache.Stamp.Users, users))
        {
            cache.Assemblies = [.. build.LoadedAssemblies];
            cache.Stamp = (bricks, users);
        }

        return Create(entry, selection, cache.Assemblies);
    }

    /// <summary>Creates a payload carrying the selection when the source belongs to it.</summary>
    public static object Create(AssetEntry entry, IReadOnlyList<AssetEntry> selection, IEnumerable<ReflectionAssembly> assemblies)
    {
        var carried = selection.Any(candidate => candidate.AbsolutePath == entry.AbsolutePath) ? selection : [entry];
        var name = Path.GetFileNameWithoutExtension(entry.AbsolutePath);
        if (carried.Count == 1 && entry.AbsolutePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            && ComponentType(name, assemblies) is { } type)
        {
            return new ScriptDragPayload(type, name, entry.AbsolutePath);
        }

        return new ReferenceDragPayload(entry.AssetMetadata?.Id ?? Guid.Empty, name, entry.AbsolutePath, entry.IsDirectory)
        { Entries = carried };
    }

    // Rows ask for their payload every frame, and listing the types of every assembly takes milliseconds. The entries go
    // away with their assembly, so a recompiled one starts anew.
    static readonly ConditionalWeakTable<ReflectionAssembly, Dictionary<string, Type>> components = [];

    static Type? ComponentType(string name, IEnumerable<ReflectionAssembly> assemblies)
    {
        foreach (var assembly in assemblies)
        {
            if (components.GetValue(assembly, Components).TryGetValue(name, out var type))
            {
                return type;
            }
        }

        return null;
    }

    static Dictionary<string, Type> Components(ReflectionAssembly assembly)
    {
        var found = new Dictionary<string, Type>();
        foreach (var type in Types(assembly).Where(typeof(Component).IsAssignableFrom))
        {
            _ = found.TryAdd(type.Name, type);
        }

        return found;
    }

    static IEnumerable<Type> Types(ReflectionAssembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.OfType<Type>(); }
        catch (NotSupportedException) { return []; }
    }
}
