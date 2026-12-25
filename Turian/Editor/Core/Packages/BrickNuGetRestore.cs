using MASS4.Bricks;
using NuGet.Versioning;

namespace Turian.Editor.Core;

/// <summary>The packages a brick's committed <c>Precast~/lib</c> copies came from.</summary>
/// <param name="Version">The package version the sync recorded.</param>
/// <param name="Files">The assembly file names copied into <c>Precast~/lib</c>.</param>
public sealed record SyncedPackage(string Version, IReadOnlyList<string> Files);

/// <summary>
/// Restores the NuGet packages of loaded bricks into the project's hermetic cache, so the editor resolves what a
/// brick's prebuilt assemblies reference. One generated stub project merges every loaded brick's <c>nuget</c> map,
/// which keeps a single lock file and one place for the version policy.
/// </summary>
public static partial class BrickNuGetRestore
{
    /// <summary>The folder, inside the project's <c>Bricks</c> directory, holding the merged stub project.</summary>
    public const string RestoreDirectoryName = "NuGet";

    /// <summary>The merged stub project restored for the loaded bricks.</summary>
    public const string StubProjectFileName = "BrickPackages.csproj";

    /// <summary>The lock file a restore writes beside the stub; a later restore runs locked against it.</summary>
    public const string LockFileName = "packages.lock.json";

    /// <summary>The record a <c>sync-precast</c> writes beside the copies, naming what came from which package.</summary>
    public const string SyncRecordFileName = "nuget-sync.json";

    /// <summary>The config that restricts the restore to given package sources.</summary>
    public const string NuGetConfigFileName = "NuGet.config";

    /// <summary>The folder, inside the project's <c>.Cache</c>, holding the restored packages.</summary>
    public const string CacheDirectoryName = "NuGet";

    /// <summary>The restored packages inside the cache directory.</summary>
    public const string PackagesDirectoryName = "packages";

    const string ProjectCacheDirectoryName = ".Cache";

    static readonly IReadOnlyDictionary<string, SyncedPackage> NoSyncedPackages =
        new Dictionary<string, SyncedPackage>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Restores the unified <c>nuget</c> maps of <paramref name="bricks"/> and returns the restored package folders.
    /// A map already covered by bricks' committed <c>Precast~</c> copies restores nothing, so a project whose bricks
    /// ship their copies loads offline.
    /// </summary>
    /// <param name="bricks">The loaded bricks.</param>
    /// <param name="projectRoot">The project folder, holding <c>Bricks</c> and <c>.Cache</c>.</param>
    /// <param name="logger">Receives restore failures.</param>
    /// <param name="platform">The build platform.</param>
    /// <param name="sources">Restrict the restore to these package sources, as for a private feed; the machine's own sources when none.</param>
    /// <returns>The restored package folders; empty when no brick maps a package or the copies already cover them.</returns>
    /// <exception cref="PackageException">The maps conflict, or the restore fails.</exception>
    public static IReadOnlyList<string> EnsureRestored(IEnumerable<ResolvedPackage> bricks, string projectRoot,
        ILogger logger, string platform = "desktop", IReadOnlyList<string>? sources = null)
    {
        ArgumentNullException.ThrowIfNull(bricks);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentNullException.ThrowIfNull(logger);

        var resolved = bricks.ToArray();
        IReadOnlyDictionary<string, string> unified;
        try
        {
            unified = BrickNuGet.UnifyVersions(resolved, platform);
        }
        catch (InvalidOperationException ex)
        {
            throw new PackageException(ex.Message, ex);
        }

        if (unified.Count == 0)
        {
            return [];
        }

        if (CoveredByPrecast(resolved, unified))
        {
            logger.LogInformation("Brick NuGet packages are already committed in Precast~, so nothing was restored");
            return [];
        }

        var stub = Path.Combine(projectRoot, ProjectManifest.DirectoryName, RestoreDirectoryName);
        var packages = Path.Combine(projectRoot, ProjectCacheDirectoryName, CacheDirectoryName, PackagesDirectoryName);
        // A restore that had to raise versions left them in the lock file; they still count as current.
        var effective = EffectiveVersions(projectRoot, unified);
        if (IsRestoreCurrent(stub, packages, effective, sources))
        {
            logger.LogDebug("The bricks' NuGet packages are already restored for their current maps");
            return PackageDirectories(packages, effective);
        }

        Directory.CreateDirectory(stub);
        Directory.CreateDirectory(packages);
        var map = unified;
        for (var attempt = 0; ; attempt++)
        {
            WriteStub(stub, map, sources);
            if (DropStaleLockFile(stub, map))
            {
                logger.LogInformation("The bricks' lock file no longer matches their maps, so it was rewritten");
            }

            try
            {
                RunRestore(stub, packages, logger);
                return PackageDirectories(packages, map);
            }
            catch (PackageException ex)
            {
                var raised = RaiseDowngrades(map, ex.Message);
                if (raised is null || attempt >= MaxRaiseRetries)
                {
                    throw;
                }

                var previous = map;
                logger.LogInformation("Raising {Packages} to the versions other packages require and restoring again",
                    string.Join(", ", raised.Where(p => previous[p.Key] != p.Value)
                        .Select(static p => $"{p.Key} {p.Value}")));
                map = raised;
            }
        }
    }

    const int MaxRaiseRetries = 3;

    [GeneratedRegex(@"Detected package downgrade: (?<id>\S+) from (?<higher>\S+) to ")]
    private static partial Regex DowngradeLine();

    /// <summary>
    /// Raises each package a restore reported as downgraded (NU1605) to the version a dependency requires, so a brick
    /// pinning one package of a family below what another pulls in does not fail the restore.
    /// </summary>
    /// <param name="map">Package id -> version the stub pinned.</param>
    /// <param name="output">The failed restore's output.</param>
    /// <returns>A copy of <paramref name="map"/> with the raised versions; null when nothing could be raised.</returns>
    internal static IReadOnlyDictionary<string, string>? RaiseDowngrades(IReadOnlyDictionary<string, string> map,
        string output)
    {
        var raised = new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (Match line in DowngradeLine().Matches(output))
        {
            var id = line.Groups["id"].Value;
            var higher = line.Groups["higher"].Value;
            if (raised.TryGetValue(id, out var current) && NuGetVersion.TryParse(higher, out var target)
                && NuGetVersion.TryParse(current, out var pinned) && target > pinned)
            {
                raised[id] = higher;
                changed = true;
            }
        }

        return changed ? raised : null;
    }

    /// <summary>
    /// The unified map with the versions the project's stub lock file pins above it, which is what an earlier restore
    /// that raised versions wrote. Generated projects use these so they agree with the restored packages.
    /// </summary>
    /// <param name="projectRoot">The project folder, holding <c>Bricks</c>.</param>
    /// <param name="unified">Package id -> unified version.</param>
    /// <returns>A map with each package at the higher of its unified and locked version.</returns>
    public static IReadOnlyDictionary<string, string> EffectiveVersions(string projectRoot,
        IReadOnlyDictionary<string, string> unified)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentNullException.ThrowIfNull(unified);

        var lockFile = Path.Combine(projectRoot, ProjectManifest.DirectoryName, RestoreDirectoryName, LockFileName);
        var pinned = File.Exists(lockFile) ? ReadPinned(lockFile) : null;
        if (pinned is null)
        {
            return unified;
        }

        var effective = new Dictionary<string, string>(unified, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, version) in unified)
        {
            if (pinned.TryGetValue(id, out var locked) && NuGetVersion.TryParse(locked, out var high)
                && NuGetVersion.TryParse(version, out var low) && high > low)
            {
                effective[id] = locked;
            }
        }

        return effective;
    }

    /// <summary>
    /// The packages a brick's committed <c>Precast~/lib</c> copies came from, as <c>sync-precast</c> recorded them.
    /// </summary>
    /// <param name="brickRoot">The brick folder.</param>
    /// <returns>The synced packages by id; empty when the brick was never synced or the record is unreadable.</returns>
    public static IReadOnlyDictionary<string, SyncedPackage> SyncedPackages(string brickRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(brickRoot);

        var synced = new Dictionary<string, SyncedPackage>(StringComparer.OrdinalIgnoreCase);
        foreach (var payload in BrickAssemblies.PrecastDirectories(brickRoot))
        {
            foreach (var (package, entry) in ReadSyncedPackages(payload))
            {
                synced.TryAdd(package, entry);
            }
        }

        return synced;
    }

    internal static IReadOnlyDictionary<string, SyncedPackage> ReadSyncedPackages(string payload)
    {
        var path = Path.Combine(payload, SyncRecordFileName);
        if (!File.Exists(path))
        {
            return NoSyncedPackages;
        }

        try
        {
            return ParseSyncedPackages(JsonNode.Parse(File.ReadAllText(path))?["packages"]?.AsObject());
        }
        catch (JsonException)
        {
            return NoSyncedPackages;
        }
    }

    static IReadOnlyDictionary<string, SyncedPackage> ParseSyncedPackages(JsonObject? packages)
    {
        var synced = new Dictionary<string, SyncedPackage>(StringComparer.OrdinalIgnoreCase);
        foreach (var (package, entry) in packages ?? new JsonObject())
        {
            if (ReadSyncedEntry(entry) is { } record)
            {
                synced[package] = record;
            }
        }
        return synced;
    }

    static SyncedPackage? ReadSyncedEntry(JsonNode? entry)
    {
        if (entry?.AsObject()["version"]?.GetValue<string>() is not { } version)
        {
            return null;
        }
        return new SyncedPackage(version, ReadSyncedFileNames(entry["files"]));
    }

    static IReadOnlyList<string> ReadSyncedFileNames(JsonNode? files) =>
        [.. files?.AsArray().Select(static file => file?.GetValue<string>()).OfType<string>() ?? []];

    /// <summary>
    /// Whether every unified package is already committed beside a brick's prebuilt assembly, which is what lets a
    /// fresh clone load its bricks without reaching a feed.
    /// </summary>
    /// <param name="bricks">The loaded bricks.</param>
    /// <param name="unified">Package id -> unified version.</param>
    /// <returns>True when one brick's copies cover every package at the unified version.</returns>
    static bool CoveredByPrecast(IEnumerable<ResolvedPackage> bricks, IReadOnlyDictionary<string, string> unified)
    {
        var records = bricks.SelectMany(static brick => BrickAssemblies.PrecastDirectories(brick)
            .Select(static payload => (Payload: payload, Synced: ReadSyncedPackages(payload)))).ToList();
        return unified.All(package => records.Any(record => record.Synced.TryGetValue(package.Key, out var synced)
            && SameVersion(synced.Version, package.Value)
            && synced.Files.All(file => File.Exists(Path.Combine(record.Payload,
                "lib", file)))));
    }

    static bool SameVersion(string left, string right)
    {
        try
        {
            return NuGetVersion.Parse(left) == NuGetVersion.Parse(right);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Writes the merged stub project for <paramref name="unified"/> into <paramref name="directory"/>.</summary>
    /// <param name="directory">The folder holding the stub project.</param>
    /// <param name="unified">Package id -> unified version.</param>
    /// <param name="sources">Package sources to restrict the restore to; the machine's own sources when none.</param>
    public static void WriteStub(string directory, IReadOnlyDictionary<string, string> unified,
        IReadOnlyList<string>? sources = null)
    {
        ArgumentNullException.ThrowIfNull(unified);

        File.WriteAllText(Path.Combine(directory, StubProjectFileName), StubProjectText(unified));
        if (sources is { Count: > 0 })
        {
            File.WriteAllText(Path.Combine(directory, NuGetConfigFileName), NuGetConfigText(sources));
        }
    }

    static string StubProjectText(IReadOnlyDictionary<string, string> unified)
    {
        var references = string.Join(Environment.NewLine,
            unified.OrderBy(static p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Select(static p => $"    <PackageReference Include=\"{p.Key}\" Version=\"{p.Value}\" />"));
        return $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <!-- Generated from the bricks' nuget maps; edits are overwritten. To add a NuGet package of your own,
                   list it in the "nuget" map of a brick in the project's Bricks folder (package.json). -->
              <PropertyGroup>
                <TargetFramework>{{StubTargetFramework}}</TargetFramework>
                <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
              </PropertyGroup>
              <ItemGroup>
            {{references}}
              </ItemGroup>
            </Project>
            """.ReplaceLineEndings("\n") + "\n";
    }

    static string NuGetConfigText(IReadOnlyList<string> sources)
    {
        var entries = string.Join(Environment.NewLine,
            sources.Select(static (source, index) => $"    <add key=\"brick{index}\" value=\"{source}\" />"));
        return $"""
            <configuration>
              <packageSources>
                <clear />
            {entries}
              </packageSources>
            </configuration>
            """.ReplaceLineEndings("\n") + "\n";
    }

    /// <summary>
    /// Whether an earlier restore already did what a restore would now: the stub and its sources are what would be
    /// written, the lock file pins exactly these packages, the restore finished (it writes <c>project.assets.json</c>
    /// last) and every package folder is there. Such a restore only costs a <c>dotnet</c> process to find nothing to do.
    /// </summary>
    static bool IsRestoreCurrent(string stub, string packages, IReadOnlyDictionary<string, string> unified,
        IReadOnlyList<string>? sources)
    {
        var config = Path.Combine(stub, NuGetConfigFileName);
        var configCurrent = sources is { Count: > 0 }
            ? File.Exists(config) && File.ReadAllText(config) == NuGetConfigText(sources)
            : !File.Exists(config);
        var project = Path.Combine(stub, StubProjectFileName);
        var lockFile = Path.Combine(stub, LockFileName);
        return configCurrent
            && File.Exists(project) && File.ReadAllText(project) == StubProjectText(unified)
            && File.Exists(lockFile) && DescribesMap(lockFile, unified)
            && File.Exists(Path.Combine(stub, "obj", "project.assets.json"))
            && PackageDirectories(packages, unified).Count == unified.Count;
    }

    /// <summary>Runs <c>dotnet restore</c> on the stub, locked when its lock file exists.</summary>
    /// <param name="directory">The folder holding the stub project.</param>
    /// <param name="packages">The hermetic packages folder the restore writes to.</param>
    /// <param name="logger">Receives the restore's outcome.</param>
    /// <exception cref="PackageException">The restore fails; the message carries the tool's output.</exception>
    public static void RunRestore(string directory, string packages, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        var locked = File.Exists(Path.Combine(directory, LockFileName));
        var arguments = $"restore \"{Path.Combine(directory, StubProjectFileName)}\"" + (locked ? " --locked-mode" : string.Empty);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(DotnetLocator.Find(), arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // A project-local packages folder keeps restores hermetic instead of sharing ~/.nuget/packages.
        process.StartInfo.Environment["NUGET_PACKAGES"] = Path.GetFullPath(packages);
        logger.LogInformation("Restoring brick NuGet packages ({Mode} mode)", locked ? "locked" : "floating");
        if (!process.Start())
        {
            throw new PackageException("Could not start dotnet restore for the bricks' NuGet packages.");
        }

        // Both pipes drain at once: a restore verbose enough to fill the error buffer would deadlock a reader that
        // waits on the output stream first.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit((int)TimeSpan.FromMinutes(10).TotalMilliseconds))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw new PackageException("Restoring the bricks' NuGet packages timed out after 10 minutes.");
        }

        if (process.ExitCode != 0)
        {
            var detail = string.Join(Environment.NewLine,
                new[] { output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult() }
                    .Where(static s => !string.IsNullOrWhiteSpace(s)));
            logger.LogError("Brick NuGet restore failed:{NewLine}{Detail}", Environment.NewLine, detail);
            throw new PackageException($"Restoring the bricks' NuGet packages failed:{Environment.NewLine}{detail}");
        }

        logger.LogInformation("Restored the bricks' NuGet packages");
    }

    /// <summary>
    /// Deletes the lock file when it no longer describes <paramref name="unified"/>. A locked restore reports a
    /// changed map as NU1004 and nothing rewrites the file, so without this a map change would leave the project's
    /// bricks unrestorable.
    /// </summary>
    /// <param name="directory">The folder holding the stub project.</param>
    /// <param name="unified">Package id -> unified version.</param>
    /// <returns>True when a stale lock file was deleted.</returns>
    public static bool DropStaleLockFile(string directory, IReadOnlyDictionary<string, string> unified)
    {
        ArgumentNullException.ThrowIfNull(unified);

        var path = Path.Combine(directory, LockFileName);
        if (!File.Exists(path) || DescribesMap(path, unified))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    /// <summary>
    /// The framework the bricks' packages restore for: the one the editor runs on, whose reference pack every SDK able
    /// to run it already has, so a restore needs no download beyond the packages themselves.
    /// </summary>
    internal static string StubTargetFramework => $"net{Environment.Version.Major}.0";

    // Whether the lock file's direct packages are exactly the unified map for this editor's framework; transitive
    // entries come from those. A lock written for another framework, such as by an editor on an older .NET, is stale.
    static bool DescribesMap(string lockFile, IReadOnlyDictionary<string, string> unified)
    {
        var pinned = ReadPinned(lockFile);
        return pinned is not null && pinned.Count == unified.Count && unified.All(package =>
            pinned.TryGetValue(package.Key, out var version) && SameVersion(version, package.Value));
    }

    // The lock file's direct packages and their versions; null when it is unreadable or not for this framework.
    static Dictionary<string, string>? ReadPinned(string lockFile)
    {
        JsonNode? locked;
        try
        {
            locked = JsonNode.Parse(File.ReadAllText(lockFile))?["dependencies"];
        }
        catch (JsonException)
        {
            return null;
        }

        if (locked is not JsonObject frameworks || !frameworks.ContainsKey(StubTargetFramework))
        {
            return null;
        }

        var pinned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var framework in frameworks)
        {
            foreach (var package in framework.Value?.AsObject() ?? [])
            {
                var entry = package.Value?.AsObject();
                if (entry?["type"]?.GetValue<string>() is not ("Direct" or "Project"))
                {
                    continue;
                }

                pinned[package.Key] = entry["resolved"]?.GetValue<string>()
                    ?? (entry["requested"]?.GetValue<string>() ?? string.Empty).Trim('[', ']');
            }
        }

        return pinned;
    }

    /// <summary>The machine's shared packages folder: <c>NUGET_PACKAGES</c>, else <c>~/.nuget/packages</c>.</summary>
    /// <returns>The folder restores write to without further configuration.</returns>
    internal static string DefaultPackagesFolder() =>
        Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    /// <summary>The restored folders of <paramref name="unified"/> under <paramref name="packagesRoot"/>.</summary>
    /// <param name="packagesRoot">The hermetic packages folder.</param>
    /// <param name="unified">Package id -> unified version.</param>
    /// <returns>The folders that exist; a package the restore did not write is left out.</returns>
    public static IReadOnlyList<string> PackageDirectories(string packagesRoot, IReadOnlyDictionary<string, string> unified)
    {
        ArgumentNullException.ThrowIfNull(unified);

        return [.. unified.Select(p => Path.Combine(packagesRoot, p.Key.ToLowerInvariant(), p.Value))
            .Where(Directory.Exists).Order(StringComparer.Ordinal)];
    }
}
