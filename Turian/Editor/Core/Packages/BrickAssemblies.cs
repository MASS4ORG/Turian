using MASS4.Bricks;

namespace Turian.Editor.Core;

/// <summary>
/// The prebuilt assemblies a brick ships: <c>Precast~/lib</c> for what games run and the editor loads, and
/// <c>Precast~/editor</c> for what only the editor loads.
/// </summary>
public static partial class BrickAssemblies
{
    /// <summary>The folder, at a v1 brick's root, that holds its prebuilt payload; v2 bricks name it by role.</summary>
    public const string PrecastFolder = "Precast~";

    /// <summary>A brick's prebuilt payload folder: <see cref="PrecastFolder"/>, or the v2 <c>precast</c> role.</summary>
    /// <param name="brick">The resolved brick.</param>
    /// <returns>The folder; it may not exist.</returns>
    public static string PrecastDirectory(ResolvedPackage brick)
    {
        ArgumentNullException.ThrowIfNull(brick);
        return BrickLayout.PathOf(brick.RootPath, brick.Manifest, BrickLayout.Precast);
    }

    /// <summary>
    /// The prebuilt payload folder of the brick folder at <paramref name="brickRoot"/>; <see cref="PrecastFolder"/>
    /// for a folder without a manifest.
    /// </summary>
    /// <param name="brickRoot">The brick folder.</param>
    /// <returns>The folder; it may not exist.</returns>
    public static string PrecastDirectory(string brickRoot) =>
        File.Exists(Path.Combine(brickRoot, PackageManifest.FileName))
            ? BrickLayout.PathOf(brickRoot, PackageManifest.Load(brickRoot, ["gaya", ProjectPackages.HostName]), BrickLayout.Precast)
            : Path.Combine(brickRoot, PrecastFolder);

    /// <summary>All prebuilt payload folders in the manifest's declared order.</summary>
    /// <param name="brick">The resolved brick.</param>
    /// <returns>The payload folders.</returns>
    public static IReadOnlyList<string> PrecastDirectories(ResolvedPackage brick) =>
        BrickLayout.PathsOf(brick.RootPath, brick.Manifest, BrickLayout.Precast);

    /// <summary>All prebuilt payload folders of a brick, or the legacy folder when no manifest exists.</summary>
    /// <param name="brickRoot">The brick folder.</param>
    /// <returns>The payload folders.</returns>
    public static IReadOnlyList<string> PrecastDirectories(string brickRoot) =>
        File.Exists(Path.Combine(brickRoot, PackageManifest.FileName))
            ? BrickLayout.PathsOf(brickRoot, PackageManifest.Load(brickRoot, ["gaya", ProjectPackages.HostName]), BrickLayout.Precast)
            : [Path.Combine(brickRoot, PrecastFolder)];

    /// <summary>The file, inside <c>Precast~</c>, listing the types of the prebuilt assemblies with their type ids.</summary>
    public const string TypesFile = "types.json";

    static readonly Lock LoadLock = new();

    static int _generation;

    /// <summary>
    /// Counts the loads that brought new assemblies into the editor, so a host can notice them, for example to show the
    /// settings of a build platform an installed brick provides.
    /// </summary>
    public static int Generation => Volatile.Read(ref _generation);
    static readonly Lock ProbeLock = new();
    static readonly HashSet<string> ProbeDirectories = new(StringComparer.Ordinal);
    static readonly HashSet<string> NativeDirectories = new(StringComparer.Ordinal);
    static readonly Dictionary<string, AssemblyDependencyResolver> Resolvers = new(StringComparer.Ordinal);
    static bool _resolvingRegistered;

    /// <summary>
    /// Whether the brick has a usable prebuilt payload: assemblies in <c>Precast~</c> that were not compiled against
    /// another major or minor version of the engine.
    /// </summary>
    /// <param name="brick">The installed brick.</param>
    /// <returns>True when consumers use the payload instead of compiling the brick's sources.</returns>
    public static bool IsPrecast(ResolvedPackage brick) =>
        !Fallbacks.ContainsKey(brick.RootPath) && HasPayload(brick);

    static bool HasPayload(ResolvedPackage brick) => Payload(brick, "lib").Length > 0 || Payload(brick, "editor").Length > 0;

    /// <summary>The assemblies games run with, which user code compiles against.</summary>
    /// <param name="brick">The installed brick.</param>
    /// <returns>Absolute assembly paths, in name order.</returns>
    public static IReadOnlyList<string> RuntimeAssemblies(ResolvedPackage brick) => Find(brick, "lib");

    /// <summary>The assemblies only the editor loads, such as importers.</summary>
    /// <param name="brick">The installed brick.</param>
    /// <returns>Absolute assembly paths, in name order.</returns>
    public static IReadOnlyList<string> EditorAssemblies(ResolvedPackage brick) => Find(brick, "editor");

    /// <summary>
    /// Loads the prebuilt assemblies of <paramref name="bricks"/> into the editor and registers their
    /// <see cref="TypeIdAttribute"/> types. An assembly the process already has, such as the host's own copy of a
    /// shared library, is kept.
    /// </summary>
    /// <param name="bricks">The installed bricks.</param>
    /// <param name="logger">Receives assemblies that cannot be loaded.</param>
    /// <param name="projectRoot">The project folder; its bricks' NuGet packages are restored and probed when given.</param>
    /// <returns>Whether any assembly was newly loaded.</returns>
    public static bool Load(IEnumerable<ResolvedPackage> bricks, ILogger logger, string? projectRoot = null)
    {
        ArgumentNullException.ThrowIfNull(bricks);
        ArgumentNullException.ThrowIfNull(logger);

        var loadedAny = false;
        lock (LoadLock)
        {
            var loaded = AppDomain.CurrentDomain.GetAssemblies().Select(static a => a.GetName().Name).ToHashSet();
            var installed = bricks.Where(static b => !b.Manifest.CompileTimeOnly).ToList();
            RegisterProbing(installed, projectRoot is null ? [] : BrickNuGetRestore.EnsureRestored(installed, projectRoot, logger));
            foreach (var path in installed.SelectMany(static b => RuntimeAssemblies(b).Concat(EditorAssemblies(b))))
            {
                loadedAny |= LoadAssembly(path, loaded, logger);
            }

            foreach (var brick in installed)
            {
                RegisterTypes(brick, logger);
                RegisterModules(brick);
            }
        }

        if (loadedAny)
        {
            Interlocked.Increment(ref _generation);
        }

        return loadedAny;
    }

    // An assembly already loaded, or one that fails its checks, is skipped; a failure to load is logged, not thrown.
    static bool LoadAssembly(string path, HashSet<string?> loaded, ILogger logger)
    {
        try
        {
            if (!loaded.Add(AssemblyName.GetAssemblyName(path).Name))
            {
                return false;
            }

            VerifyLoadedDependencies(path);
            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            if (!BrokenAssemblies.Initialize(assembly, logger))
            {
                return false;
            }

            TypeRegistry.ScanAssembly(assembly);
            return true;
        }
        catch (Exception ex) when (BrokenAssemblies.IsLoadFailure(ex))
        {
            logger.LogWarning(ex, "Could not load brick assembly {Path}", path);
            return false;
        }
    }

    /// <summary>The type entries of a brick's prebuilt assemblies, which name their classes and type ids.</summary>
    /// <param name="brick">The installed brick.</param>
    /// <returns>The entries; none when the brick has no <see cref="TypesFile"/>.</returns>
    public static IReadOnlyList<UserCodeTypeEntry> PrecastTypes(ResolvedPackage brick)
    {
        if (!IsPrecast(brick))
        {
            return [];
        }

        var entries = new List<UserCodeTypeEntry>();
        foreach (var path in PrecastDirectories(brick).Select(static directory => Path.Combine(directory, TypesFile)))
        {
            entries.AddRange(ReadTypes(path));
        }

        return entries.DistinctBy(static entry => entry.TypeId).ToList();
    }

    static IReadOnlyList<UserCodeTypeEntry> ReadTypes(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }
        try
        {
            return JsonSerializer.Deserialize<UserCodeTypeManifest>(File.ReadAllText(path))?.Types ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    static void RegisterTypes(ResolvedPackage brick, ILogger logger)
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        foreach (var entry in PrecastTypes(brick))
        {
            if (TypeRegistry.TryGetType(entry.TypeId, out _))
            {
                continue;
            }

            var type = assemblies.Where(static a => !BrokenAssemblies.IsBroken(a))
                .Where(a => entry.Assembly is null || a.GetName().Name == entry.Assembly)
                .Select(a => a.GetType(entry.FullyQualifiedName)).FirstOrDefault(static t => t is not null);
            if (type is null)
            {
                logger.LogWarning("Brick {Brick}: type {Type} is not in its prebuilt assemblies", brick.Id, entry.FullyQualifiedName);
            }
            else
            {
                TypeRegistry.Register(entry.TypeId, type);
            }
        }
    }

    /// <summary>
    /// Resolves a dependency of a loaded brick assembly: first through each brick's
    /// <see cref="AssemblyDependencyResolver"/>, which sees its sidecar <c>.deps.json</c>, then by file name in the
    /// probed brick and restored package folders.
    /// </summary>
    /// <param name="name">The requested assembly name.</param>
    /// <returns>The assembly path, or null when nothing probed holds it.</returns>
    internal static string? ResolveDependency(AssemblyName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        lock (ProbeLock)
        {
            foreach (var resolver in Resolvers.Values)
            {
                if (resolver.ResolveAssemblyToPath(name) is { } resolved && File.Exists(resolved))
                {
                    return resolved;
                }
            }

            foreach (var directory in ProbeDirectories)
            {
                if (name.Name is { } simple && Path.Combine(directory, $"{simple}.dll") is { } candidate && File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Remembers where brick dependencies resolve from: each brick's prebuilt folders and resolver, and the
    /// restored package folders. Later brick loads reuse them; assemblies stay loaded until the editor restarts.
    /// </summary>
    /// <param name="bricks">The loaded bricks.</param>
    /// <param name="packageDirectories">The restored package folders.</param>
    internal static void RegisterProbing(IReadOnlyList<ResolvedPackage> bricks, IReadOnlyList<string> packageDirectories)
    {
        lock (ProbeLock)
        {
            if (!_resolvingRegistered)
            {
                AssemblyLoadContext.Default.Resolving += static (_, args) =>
                    args.Name is { } name && ResolveDependency(new AssemblyName(name)) is { } path ? LoadFromProbedPath(path) : null;
                // Bricks load into the default context, which has no LoadUnmanagedDll override to hook.
                AssemblyLoadContext.Default.ResolvingUnmanagedDll += static (_, name) => ResolveNativeLibrary(name);
                _resolvingRegistered = true;
            }

            foreach (var brick in bricks)
            {
                RegisterBrickProbing(brick);
            }

            foreach (var package in packageDirectories)
            {
                RegisterPackageProbing(package);
            }
        }
    }

    static void RegisterBrickProbing(ResolvedPackage brick)
    {
        foreach (var directory in PrecastDirectories(brick)
                     .SelectMany(static payload => new[] { Path.Combine(payload, "lib"), Path.Combine(payload, "editor") }))
        {
            if (IsPrecast(brick) && Directory.Exists(directory))
            {
                _ = ProbeDirectories.Add(directory);
            }
        }
        foreach (var native in PrecastDirectories(brick).SelectMany(static payload => new[] { "lib", "editor" }
                     .Select(role => Path.Combine(payload, role, "runtimes", RuntimeInformation.RuntimeIdentifier, "native"))))
        {
            if (IsPrecast(brick) && Directory.Exists(native))
            {
                _ = NativeDirectories.Add(native);
            }
        }
        foreach (var path in RuntimeAssemblies(brick).Concat(EditorAssemblies(brick)))
        {
            Resolvers.TryAdd(path, new AssemblyDependencyResolver(path));
        }
    }

    // The loader asks for a native library by its bare name, such as slang-compiler; probing adds the platform's file name.
    static IntPtr ResolveNativeLibrary(string name)
    {
        lock (ProbeLock)
        {
            return FindNativeLibrary(NativeDirectories, name) is { } path ? NativeLibrary.Load(path) : IntPtr.Zero;
        }
    }

    internal static string? FindNativeLibrary(IEnumerable<string> directories, string name)
    {
        string[] files = [name, $"lib{name}.so", $"{name}.so", $"lib{name}.dylib", $"{name}.dll"];
        return directories.SelectMany(directory => files.Select(file => Path.Combine(directory, file))).FirstOrDefault(File.Exists);
    }

    static void RegisterPackageProbing(string package)
    {
        if (BrickService.PreferredLibFrameworks.Select(f => Path.Combine(package, "lib", f))
                .FirstOrDefault(Directory.Exists) is { } directory)
        {
            _ = ProbeDirectories.Add(directory);
        }
    }

    static ReflectionAssembly? LoadFromProbedPath(string path)
    {
        try
        {
            return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or FileLoadException)
        {
            return null;
        }
    }

    // Games scan loaded bricks for engine modules, including bricks their own code never names.
    static void RegisterModules(ResolvedPackage brick)
    {
        var names = RuntimeAssemblies(brick).Select(static path => Path.GetFileNameWithoutExtension(path)).ToHashSet();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => !BrokenAssemblies.IsBroken(a) && a.GetName().Name is { } name && names.Contains(name)))
        {
            PrecastAssemblies.Register(assembly);
        }
    }

    static string[] Find(ResolvedPackage brick, string folder) =>
        Fallbacks.ContainsKey(brick.RootPath) ? [] : Payload(brick, folder);

    static string[] Payload(ResolvedPackage brick, string folder)
    {
        return BuiltForThisEngine(brick)
            ? [.. PrecastDirectories(brick).Select(payload => Path.Combine(payload, folder))
                .Where(Directory.Exists).SelectMany(static directory => Directory.EnumerateFiles(directory, "*.dll").Order(StringComparer.Ordinal))
                .Distinct(StringComparer.Ordinal)]
            : [];
    }

    static bool BuiltForThisEngine(ResolvedPackage brick) =>
        brick.Manifest.Precast?.LoadsOn(ProjectPackages.HostName, ProjectPackages.EngineVersion) ?? true;
}
