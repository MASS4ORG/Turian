using MASS4.StableIdentity;

namespace Turian.Engine.Core;

/// <summary>
/// Maps stable <see cref="Guid"/> identifiers (declared via <see cref="TypeIdAttribute"/>)
/// to runtime <see cref="Type"/> instances and vice versa. Used by the polymorphic JSON
/// serializers so that serialized data survives renames, namespace changes and assembly
/// moves of the annotated classes.
/// </summary>
public static class TypeRegistry
{
    static readonly ConcurrentDictionary<Guid, Type> IdToType = new();
    static readonly ConcurrentDictionary<Type, Guid> TypeToId = new();

    // Ids of released types, so objects still open in the editor can be saved and rebuilt. Weak: they can still unload.
    static readonly ConditionalWeakTable<Type, object> ReleasedTypeIds = [];
    static readonly object ScanLock = new();
    static readonly HashSet<Assembly> ScannedAssemblies = [];

    static TypeRegistry()
    {
        ScanLoadedAssemblies();
    }

    /// <summary>
    /// Scans every assembly currently loaded in the AppDomain for classes annotated with
    /// <see cref="TypeIdAttribute"/> and registers them. Already-scanned assemblies are
    /// skipped, but registrations are overwritten with the most recently scanned type so
    /// hot-reloaded user code wins over stale assemblies kept alive by lingering instances.
    /// </summary>
    public static void ScanLoadedAssemblies()
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            return;
        }

        lock (ScanLock)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                ScanAssembly(assembly);
            }
        }
    }

    /// <summary>
    /// Scans a specific assembly for <see cref="TypeIdAttribute"/>-annotated classes and
    /// registers them.
    /// </summary>
    public static void ScanAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        lock (ScanLock)
        {
            if (CollectibleAssemblies.IsReleased(assembly) || !ScannedAssemblies.Add(assembly))
            {
                return;
            }

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = [.. ex.Types.Where(static t => t is not null).Cast<Type>()];
            }
            catch
            {
                return;
            }

            foreach (var type in types)
            {
                // GetCustomAttribute resolves the attribute's own type, which can need loading a
                // dependency the scanned assembly references but that isn't present — e.g. an MSBuild-
                // pulled-in assembly like System.Composition.AttributedModel that a plain CLI process
                // never otherwise touches. That must not take down a scan of every loaded assembly.
                TypeIdAttribute? attr;
                try
                {
                    attr = type.GetCustomAttribute<TypeIdAttribute>(inherit: false);
                }
                catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException or TypeLoadException)
                {
                    continue;
                }

                if (attr is null)
                {
                    continue;
                }

                Register(attr.Id, type);
            }
        }
    }

    /// <summary>
    /// Registers a <see cref="Type"/> with its stable id. Subsequent registrations for the
    /// same id overwrite previous entries (this matters for hot-reload of user code, where
    /// a recompiled assembly produces a new <see cref="Type"/> instance for the same id).
    /// </summary>
    public static void Register(Guid id, Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (id == Guid.Empty)
        {
            throw new ArgumentException("TypeId cannot be Guid.Empty.", nameof(id));
        }

        id = CanonicalId(id);
        IdToType[id] = type;
        TypeToId[type] = id;
    }

    /// <summary>
    /// Tries to look up a registered <see cref="Type"/> by its stable id.
    /// </summary>
    public static bool TryGetType(Guid id, out Type? type)
    {
        id = CanonicalId(id);
        if (IdToType.TryGetValue(id, out type))
        {
            return true;
        }

        // An assembly annotated with this id may have loaded lazily since the last scan
        // (e.g. Turian.Engine.UI pulled in only when the first .ui asset is imported).
        ScanLoadedAssemblies();
        return IdToType.TryGetValue(id, out type);
    }

    /// <summary>
    /// Resolves built-in legacy type identifiers to the identifiers written by current serializers, following the
    /// shared MASS4.StableIdentity rename map.
    /// </summary>
    public static Guid CanonicalId(Guid id) => BuiltInTypeIds.Aliases.Canonicalize(new StableId(id)).Value;

    /// <summary>
    /// Tries to look up a registered <see cref="Type"/> by its full name, the form asset catalogs
    /// record. Only current registrations are searched, so hot-reloaded user code wins.
    /// </summary>
    public static bool TryGetType(string fullName, out Type? type)
    {
        type = IdToType.Values.FirstOrDefault(candidate => candidate.FullName == fullName);
        if (type is not null)
        {
            return true;
        }

        ScanLoadedAssemblies();
        type = IdToType.Values.FirstOrDefault(candidate => candidate.FullName == fullName);
        return type is not null;
    }

    /// <summary>
    /// Tries to look up the stable id assigned to a <see cref="Type"/>.
    /// </summary>
    public static bool TryGetId(Type type, out Guid id)
    {
        ArgumentNullException.ThrowIfNull(type);
        return TypeToId.TryGetValue(type, out id);
    }

    /// <summary>
    /// Resolves a registered <see cref="Type"/> by id, or throws if no type is registered
    /// for the given id.
    /// </summary>
    public static Type GetTypeOrThrow(Guid id)
    {
        if (TryGetType(id, out var type) && type is not null)
        {
            return type;
        }

        throw new InvalidOperationException(
            $"No type registered with TypeId '{id}'. The originating class may have been removed " +
            "or its [TypeId] attribute changed.");
    }

    /// <summary>
    /// Returns the stable id assigned to a <see cref="Type"/>, or throws if the type is
    /// not annotated with <see cref="TypeIdAttribute"/>.
    /// </summary>
    public static Guid GetIdOrThrow(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (TypeToId.TryGetValue(type, out var id))
        {
            return id;
        }

        if (ReleasedTypeIds.TryGetValue(type, out var released))
        {
            return (Guid)released;
        }

        var attr = RuntimeFeature.IsDynamicCodeSupported ? type.GetCustomAttribute<TypeIdAttribute>(inherit: false) : null;
        if (attr is not null)
        {
            Register(attr.Id, type);
            return attr.Id;
        }

        throw new InvalidOperationException(
            $"Type '{type.FullName}' is not annotated with [TypeId(\"...\")] and cannot be " +
            "polymorphically serialized. Add a stable [TypeId] attribute to the class.");
    }

    /// <summary>
    /// Returns the identity a typed key, such as a tag or an animation key, declares with
    /// <see cref="TypeIdAttribute"/>, or its registered id when it declares none.
    /// </summary>
    /// <param name="key">The key type.</param>
    public static Guid GetKeyIdOrThrow(Type key)
    {
        ArgumentNullException.ThrowIfNull(key);

        // Project scripts register their first type under the script asset's id, which hides the declared one.
        return key.GetCustomAttribute<TypeIdAttribute>(inherit: false)?.Id ?? GetIdOrThrow(key);
    }

    /// <summary>
    /// Clears all registrations and re-scans currently loaded assemblies. Intended to be
    /// called after user code is recompiled and reloaded.
    /// </summary>
    public static void Reset()
    {
        lock (ScanLock)
        {
            IdToType.Clear();
            TypeToId.Clear();
            ScannedAssemblies.Clear();
        }
        ScanLoadedAssemblies();
    }

    /// <summary>Forgets registrations and scans of assemblies released by <see cref="CollectibleAssemblies"/>.</summary>
    internal static void ReleaseCollectible()
    {
        lock (ScanLock)
        {
            ScannedAssemblies.RemoveWhere(CollectibleAssemblies.IsReleased);
            foreach (var (type, id) in TypeToId)
            {
                if (CollectibleAssemblies.IsReleased(type))
                {
                    ReleasedTypeIds.AddOrUpdate(type, id);
                }
            }

            CollectibleAssemblies.RemoveReleased(TypeToId, static type => type);
            foreach (var (id, type) in IdToType)
            {
                if (CollectibleAssemblies.IsReleased(type))
                {
                    IdToType.TryRemove(new KeyValuePair<Guid, Type>(id, type));
                }
            }
        }
    }

    /// <summary>
    /// Loads a <c>usercode.typeids.json</c> manifest from <paramref name="manifestPath"/> and
    /// registers every entry into <see cref="TypeRegistry"/> by searching all currently loaded
    /// assemblies. Intended for use in play/export runtimes where user code is compiled as a
    /// static project reference (so no <c>[TypeId]</c> attributes exist on user types).
    /// </summary>
    public static void RegisterFromManifest(string manifestPath, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        var fullPath = Path.GetFullPath(manifestPath);
        RegisterFromManifest(new FileContentDirectory(Path.GetDirectoryName(fullPath)!), Path.GetFileName(fullPath),
            logger);
    }

    /// <summary>
    /// Registers every entry of the <c>usercode.typeids.json</c> manifest in <paramref name="content"/>, such as
    /// a game's packaged assets, by searching all currently loaded assemblies.
    /// </summary>
    /// <param name="content">The location holding the manifest.</param>
    /// <param name="manifest">The manifest path relative to <paramref name="content"/>.</param>
    /// <param name="logger">Receives registration progress and failures.</param>
    public static void RegisterFromManifest(IContentDirectory content, string manifest, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(logger);

        using var doc = ReadManifest(content, manifest, logger);
        if (doc is null || !doc.RootElement.TryGetProperty("Types", out var typesArray))
        {
            return;
        }

        // A single-file game bundles the user assembly, so there is no DLL above to load; it is
        // loaded by name instead.
        var assemblyName = ReadString(doc.RootElement, "AssemblyName");
        if (assemblyName is { Length: > 0 })
        {
            LoadAssemblyByName(assemblyName, logger);
        }

        var allAssemblies = AppDomain.CurrentDomain.GetAssemblies();
        var registered = typesArray.EnumerateArray().Count(entry =>
            RegisterManifestEntry(entry, allAssemblies, logger, assemblyName));

        logger.LogInformation("Registered {Count}/{Total} user type(s) from manifest", registered,
            typesArray.GetArrayLength());
    }

    static JsonDocument? ReadManifest(IContentDirectory content, string manifest, ILogger logger)
    {
        if (!content.Exists(manifest))
        {
            logger.LogDebug("User-code type manifest not found at {Path} in {Content}; user types will not be registered",
                manifest, content.Id);
            return null;
        }

        try
        {
            return JsonDocument.Parse(content.ReadAllText(manifest));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to parse user-code type manifest at {Path} in {Content}", manifest,
                content.Id);
            return null;
        }
    }

    static void LoadAssemblyByName(string assemblyName, ILogger logger)
    {
        try { Assembly.Load(new AssemblyName(assemblyName)); }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            logger.LogWarning(ex, "Could not load user assembly {AssemblyName}", assemblyName);
        }
    }

    static bool RegisterManifestEntry(JsonElement entry, Assembly[] assemblies, ILogger logger, string? defaultAssembly)
    {
        var fqn = ReadString(entry, "FullyQualifiedName");
        if (string.IsNullOrEmpty(fqn) || !Guid.TryParse(ReadString(entry, "TypeId"), out var typeId))
        {
            return false;
        }

        // A game ships without its editor-only assemblies.
        if (entry.TryGetProperty("EditorOnly", out var editorOnly) && editorOnly.ValueKind == JsonValueKind.True)
        {
            return false;
        }

        var declaredAssembly = ReadString(entry, "Assembly") ?? defaultAssembly;
        var type = ResolveManifestType(fqn, declaredAssembly, assemblies, logger);
        if (type is null)
        {
            logger.LogWarning("User type '{Fqn}' not found in its declared assembly; skipping", fqn);
            return false;
        }

        Register(typeId, type);
        logger.LogDebug("TypeRegistry: {Fqn} → {TypeId}", fqn, typeId);
        return true;
    }

    static Type? ResolveManifestType(string fqn, string? declaredAssembly, Assembly[] assemblies, ILogger logger)
    {
        // A single-file game loads a referenced user assembly only on first use, so load it by name.
        if (declaredAssembly is { Length: > 0 } assemblyName
            && assemblies.All(asm => asm.GetName().Name != assemblyName))
        {
            LoadAssemblyByName(assemblyName, logger);
            assemblies = AppDomain.CurrentDomain.GetAssemblies();
        }

        var candidates = string.IsNullOrEmpty(declaredAssembly)
            ? assemblies
            : assemblies.Where(asm => asm.GetName().Name == declaredAssembly);
        return candidates.Select(asm => asm.GetType(fqn)).FirstOrDefault(candidate => candidate is not null);
    }

    static string? ReadString(JsonElement entry, string property) =>
        entry.TryGetProperty(property, out var value) ? value.GetString() : null;

    /// <summary>
    /// Returns the count of currently registered types. Mainly useful for diagnostics
    /// and tests.
    /// </summary>
    public static int Count => IdToType.Count;
}
