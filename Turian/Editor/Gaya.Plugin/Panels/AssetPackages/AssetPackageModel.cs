using System.Text.Json;

namespace Gaya.Plugin.Turian;

/// <summary>Why a file sits where it does, strongest claim first.</summary>
enum AssetPackageWhy
{
    /// <summary>The user put it in the package.</summary>
    Assigned,

    /// <summary>Marked to ship whether or not something uses it.</summary>
    Always,

    /// <summary>The startup scene or a project setting.</summary>
    Startup,

    /// <summary>A folder rule of the package.</summary>
    Folder,

    /// <summary>A label rule of the package.</summary>
    Label,

    /// <summary>A project script refers to it.</summary>
    Script,

    /// <summary>Something else in the package needs it.</summary>
    Dependency,

    /// <summary>Nothing uses it.</summary>
    Unused,

    /// <summary>The user left it out.</summary>
    LeftOut,

    /// <summary>Left out although the build needs it.</summary>
    Needed,
}

/// <summary>A project file as the packages see it: its imported parts counted as one.</summary>
/// <param name="Id">The source asset.</param>
/// <param name="Path">Its place in the project.</param>
/// <param name="Type">A short type name.</param>
/// <param name="Bytes">Its size with every part.</param>
/// <param name="Estimated">Whether the size is the imported one because no build stored it yet.</param>
/// <param name="Packable">Whether it can go in a package; scripts cannot.</param>
sealed record AssetPackageFile(Guid Id, string Path, string Type, long Bytes, bool Estimated, bool Packable)
{
    /// <summary>The files it refers to.</summary>
    public HashSet<Guid> Uses { get; } = [];

    /// <summary>The files referring to it.</summary>
    public HashSet<Guid> UsedBy { get; } = [];

    /// <summary>The file name.</summary>
    public string Name => System.IO.Path.GetFileName(Path);

    /// <summary>The folder holding it.</summary>
    public string Folder => System.IO.Path.GetDirectoryName(Path)?.Replace('\\', '/') ?? string.Empty;
}

/// <summary>A package with what it holds, unused files aside.</summary>
/// <param name="Id">The package name.</param>
/// <param name="IsDefault">Whether startup assets and unassigned ones go here.</param>
/// <param name="Definition">The authored package; a placeholder while the project has none.</param>
/// <param name="Count">Files listed under it.</param>
/// <param name="Bytes">Their total size.</param>
/// <param name="Estimated">Whether any of those sizes is an estimate.</param>
sealed record AssetPackageInfo(string Id, bool IsDefault, BuildPackageDefinition Definition, int Count, long Bytes,
    bool Estimated);

/// <summary>What stops the build from being packaged.</summary>
enum AssetPackageProblemKind
{
    /// <summary>Left out, but something in the build needs it.</summary>
    LeftOutButNeeded,

    /// <summary>A package lists an asset that is gone.</summary>
    AssignedButGone,

    /// <summary>An asset uses something that cannot be packaged.</summary>
    Unpackable,

    /// <summary>The package settings themselves are invalid.</summary>
    Invalid,
}

/// <summary>One thing that stops the build from being packaged.</summary>
/// <param name="Kind">What is wrong.</param>
/// <param name="Ids">The assets concerned.</param>
/// <param name="Users">What needs them.</param>
/// <param name="Message">The policy error, for <see cref="AssetPackageProblemKind.Invalid"/>.</param>
sealed record AssetPackageProblem(AssetPackageProblemKind Kind, IReadOnlyList<Guid> Ids, IReadOnlyList<Guid> Users,
    string Message = "");

/// <summary>What a tree row stands for.</summary>
enum AssetPackageRowKind
{
    /// <summary>A package.</summary>
    Package,

    /// <summary>A file.</summary>
    File,

    /// <summary>A folder rule.</summary>
    FolderRule,

    /// <summary>A label rule.</summary>
    LabelRule,

    /// <summary>What a package holds only because something in it needs it.</summary>
    Pulled,

    /// <summary>What ships although nothing uses it.</summary>
    Unused,

    /// <summary>What the build does not contain.</summary>
    LeftOut,
}

/// <summary>One row of the package tree.</summary>
/// <param name="Key">The row's stable identity.</param>
/// <param name="Depth">Its nesting level.</param>
/// <param name="Kind">What it stands for.</param>
/// <param name="Name">What it is called: a file name, rule or package.</param>
/// <param name="HasChildren">Whether rows nest under it.</param>
sealed record AssetPackageRow(string Key, int Depth, AssetPackageRowKind Kind, string Name, bool HasChildren)
{
    /// <summary>The file of a file row.</summary>
    public Guid File { get; init; }

    /// <summary>The package the row sits in, or null in the unused and left out groups.</summary>
    public string? Package { get; init; }

    /// <summary>The group the row sits in: a package, the unused files or the left out ones.</summary>
    public AssetPackageRowKind Section { get; init; } = AssetPackageRowKind.Package;

    /// <summary>Why a file row is where it is.</summary>
    public AssetPackageWhy Why { get; init; }

    /// <summary>The file that needs a pulled in one.</summary>
    public Guid NeededBy { get; init; }

    /// <summary>How many files a package or group holds.</summary>
    public int Count { get; init; }

    /// <summary>The size of the file or of what the row holds.</summary>
    public long Bytes { get; init; }

    /// <summary>Whether <see cref="Bytes"/> is partly estimated.</summary>
    public bool Estimated { get; init; }
}

/// <summary>
/// What each package of a delivery policy holds, computed from the imported assets and turned into tree rows. Has no
/// GUI, so it can be tested alone.
/// </summary>
sealed partial class AssetPackageModel
{
    static readonly Dictionary<string, AssetPackageWhy> Reasons = new(StringComparer.Ordinal)
    {
        ["explicit root"] = AssetPackageWhy.Assigned,
        ["always include"] = AssetPackageWhy.Always,
        ["startup or settings root"] = AssetPackageWhy.Startup,
        ["folder"] = AssetPackageWhy.Folder,
        ["label"] = AssetPackageWhy.Label,
        ["used by a script"] = AssetPackageWhy.Script,
        ["dependency"] = AssetPackageWhy.Dependency,
        ["legacy untracked"] = AssetPackageWhy.Unused,
    };

    readonly Dictionary<Guid, AssetPackageFile> files = [];
    readonly Dictionary<Guid, Guid> fileOfPart = [];
    readonly Dictionary<Guid, HashSet<string>> labels = [];
    readonly Dictionary<string, Dictionary<Guid, AssetPackageWhy>> contents = new(StringComparer.Ordinal);
    readonly List<AssetPackageInfo> packages = [];
    readonly List<AssetPackageProblem> problems = [];
    readonly Dictionary<Guid, AssetPackageWhy> unused = [];
    readonly Dictionary<Guid, AssetPackageWhy> leftOut = [];
    readonly Dictionary<Guid, Guid> neededBy = [];
    BuildDelivery delivery = new();

    /// <summary>Every file of the inventory, scripts included, by source id.</summary>
    public IReadOnlyDictionary<Guid, AssetPackageFile> Files => files;

    /// <summary>The packages, the default one first.</summary>
    public IReadOnlyList<AssetPackageInfo> Packages => packages;

    /// <summary>What stops the build.</summary>
    public IReadOnlyList<AssetPackageProblem> Problems => problems;

    /// <summary>Whether unused files ship.</summary>
    public bool ShipsUnused => delivery.LegacyShipUntracked;

    /// <summary>The default package's name.</summary>
    public string DefaultPackage => packages.FirstOrDefault(static p => p.IsDefault)?.Id ?? string.Empty;

    /// <summary>The files that ship only because unused assets are included.</summary>
    public IReadOnlyCollection<Guid> Unused => unused.Keys;

    /// <summary>Every file in the build.</summary>
    public IEnumerable<AssetPackageFile> Shipped =>
        contents.Values.SelectMany(static c => c.Keys).Concat(unused.Keys).Distinct().Select(id => files[id]);

    /// <summary>The source file of an imported part, or the id itself when it is unknown.</summary>
    public Guid FileOf(Guid part) => fileOfPart.GetValueOrDefault(part, part);

    /// <summary>The packages holding a file.</summary>
    public IEnumerable<(string Package, AssetPackageWhy Why)> PlacementsOf(Guid file) =>
        packages.Where(p => contents[p.Id].ContainsKey(file)).Select(p => (p.Id, contents[p.Id][file]))
            .Concat(unused.ContainsKey(file) && DefaultPackage.Length > 0
                ? [(DefaultPackage, AssetPackageWhy.Unused)]
                : []);

    /// <summary>The package the user assigned a file to, or null when its place is automatic.</summary>
    public string? AssignedTo(Guid file) =>
        delivery.Packages.FirstOrDefault(p => p.Roots.Any(id => FileOf(id) == file))?.Id;

    /// <summary>Whether the user left a file out.</summary>
    public bool IsExcluded(Guid file) => delivery.Exclude.Any(id => FileOf(id) == file);

    /// <summary>Whether the file is marked to ship regardless of use.</summary>
    public bool IsKept(Guid file) => delivery.AlwaysInclude.Any(id => FileOf(id) == file);

    /// <summary>The path from a root of the build to the file, both ends included; empty when nothing leads to it.</summary>
    public IReadOnlyList<Guid> Chain(Guid file)
    {
        var parents = Parents();
        if (!parents.ContainsKey(file))
        {
            return [];
        }

        List<Guid> chain = [file];
        while (parents[chain[^1]] is var parent && parent != Guid.Empty && !chain.Contains(parent))
        {
            chain.Add(parent);
        }

        chain.Reverse();
        return chain;
    }

    /// <summary>Plans the packages. A policy that cannot be built still yields rows, along with its problems.</summary>
    /// <param name="inventory">The imported assets.</param>
    /// <param name="delivery">The authored policy.</param>
    /// <param name="defaultId">The name of the implicit default package.</param>
    /// <param name="platform">The profile's platform.</param>
    /// <param name="stored">Stored sizes from the newest build, by asset.</param>
    public static AssetPackageModel Build(BuildManifest inventory, BuildDelivery delivery, string defaultId,
        string? platform, IReadOnlyDictionary<Guid, long> stored)
    {
        var model = new AssetPackageModel { delivery = delivery };
        model.ReadFiles(inventory, stored);
        model.Place(inventory, defaultId, platform);
        return model;
    }

    void ReadFiles(BuildManifest inventory, IReadOnlyDictionary<Guid, long> stored)
    {
        var groups = inventory.Assets.GroupBy(static a => a.SourceGuid == Guid.Empty ? a.Id : a.SourceGuid);
        foreach (var group in groups)
        {
            var source = group.FirstOrDefault(a => a.Id == group.Key) ?? group.First();
            var packed = group.Where(static a => a.Packages.Count > 0).ToArray();
            files[group.Key] = new AssetPackageFile(group.Key,
                source.ProjectRelativePath.Length > 0 ? source.ProjectRelativePath : group.Key.ToString("N")[..8],
                BuildAssetInventory.TypeName(source.AssetType),
                packed.Sum(a => stored.TryGetValue(a.Id, out var bytes) ? bytes : a.RawBytes),
                packed.Any(a => !stored.ContainsKey(a.Id)), packed.Length > 0);
            labels[group.Key] = [.. group.SelectMany(static a => a.Labels)];
            foreach (var part in group)
            {
                fileOfPart[part.Id] = group.Key;
            }
        }

        foreach (var asset in inventory.Assets)
        {
            var from = FileOf(asset.Id);
            foreach (var to in asset.DirectDependencies.Concat(asset.OapDependencies).Select(FileOf))
            {
                if (to != from && files.TryGetValue(to, out var target))
                {
                    files[from].Uses.Add(to);
                    target.UsedBy.Add(from);
                }
            }
        }
    }

    void Place(BuildManifest inventory, string defaultId, string? platform)
    {
        var implicitId = BuildPackagePlanner.IsValidPackageId(defaultId) ? defaultId : "base";
        var definitions = delivery.Packages.Count == 0
            ? [new BuildPackageDefinition { Id = implicitId }]
            : delivery.Packages;
        var plan = Plan(inventory, implicitId, platform);

        var defaultPackage = definitions
            .Where(p => p.Role == BuildPackageRole.Base && (p.Platforms.Count == 0 || platform is null ||
                p.Platforms.Contains(platform, StringComparer.OrdinalIgnoreCase)))
            .OrderByDescending(p => p.Id == delivery.DefaultPackage)
            .ThenBy(static p => p.Id, StringComparer.Ordinal).FirstOrDefault()?.Id;
        var blocked = problems.Where(static p => p.Kind == AssetPackageProblemKind.LeftOutButNeeded)
            .SelectMany(static p => p.Ids).ToHashSet();

        foreach (var definition in definitions)
        {
            var reasons = plan?.Attribution.GetValueOrDefault(definition.Id);
            var held = (reasons ?? new Dictionary<Guid, string>())
                .GroupBy(x => FileOf(x.Key), x => Reasons.GetValueOrDefault(x.Value, AssetPackageWhy.Dependency))
                .Where(g => !blocked.Contains(g.Key) && files.ContainsKey(g.Key))
                .ToDictionary(static g => g.Key, static g => g.Min());
            contents[definition.Id] = held;
        }

        var used = contents.Values.SelectMany(static c => c)
            .Where(static x => x.Value != AssetPackageWhy.Unused).Select(static x => x.Key).ToHashSet();
        foreach (var held in contents.Values)
        {
            foreach (var (file, _) in held.Where(static x => x.Value == AssetPackageWhy.Unused).ToList())
            {
                held.Remove(file);
                if (!used.Contains(file))
                {
                    unused[file] = AssetPackageWhy.Unused;
                }
            }
        }

        var shipped = used.Concat(unused.Keys).ToHashSet();
        foreach (var file in files.Values.Where(static f => f.Packable))
        {
            if (blocked.Contains(file.Id))
            {
                leftOut[file.Id] = AssetPackageWhy.Needed;
            }
            else if (IsExcluded(file.Id))
            {
                leftOut[file.Id] = AssetPackageWhy.LeftOut;
            }
            else if (plan is not null && !shipped.Contains(file.Id))
            {
                leftOut[file.Id] = AssetPackageWhy.Unused;
            }
        }

        packages.AddRange(definitions
            .OrderByDescending(p => p.Id == defaultPackage)
            .Select(p => new AssetPackageInfo(p.Id, p.Id == defaultPackage, p, contents[p.Id].Count,
                contents[p.Id].Keys.Sum(id => files[id].Bytes), contents[p.Id].Keys.Any(id => files[id].Estimated))));
    }

    // Drops what the planner rejects and plans again, so every problem is found and the tree still fills.
    BuildDeliveryPlan? Plan(BuildManifest inventory, string defaultId, string? platform)
    {
        var trial = JsonSerializer.Deserialize<BuildDelivery>(JsonSerializer.Serialize(delivery))!;
        Dictionary<AssetPackageProblemKind, (HashSet<Guid> Ids, HashSet<Guid> Users)> found = [];
        BuildDeliveryPlan? plan = null;
        while (plan is null)
        {
            try
            {
                plan = BuildPackagePlanner.Plan(inventory, trial, defaultId, platform);
            }
            catch (BuildPlanException error)
            {
                var file = FileOf(error.AssetId);
                var excluded = trial.Exclude.RemoveAll(id => id == error.AssetId || id == file) > 0;
                var listed = trial.AlwaysInclude.RemoveAll(id => id == error.AssetId) +
                    trial.Packages.Sum(p => p.Roots.RemoveAll(id => id == error.AssetId));
                var kind = excluded ? AssetPackageProblemKind.LeftOutButNeeded
                    : listed > 0 ? AssetPackageProblemKind.AssignedButGone
                    : AssetPackageProblemKind.Unpackable;
                if (!found.TryGetValue(kind, out var sets))
                {
                    found[kind] = sets = ([], []);
                }

                sets.Ids.Add(excluded ? file : error.AssetId);
                if (error.RequiredBy is { } user)
                {
                    sets.Users.Add(FileOf(user));
                }

                if (kind == AssetPackageProblemKind.Unpackable)
                {
                    if (!trial.LegacyShipUntracked)
                    {
                        trial.LegacyShipUntracked = true;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch (InvalidOperationException error)
            {
                problems.Add(new AssetPackageProblem(AssetPackageProblemKind.Invalid, [], [], error.Message));
                break;
            }
        }

        problems.AddRange(found.Select(static p =>
            new AssetPackageProblem(p.Key, [.. p.Value.Ids], [.. p.Value.Users])));
        return plan;
    }

    // Breadth first from everything chosen or needed by itself, so each file gets its shortest way in.
    Dictionary<Guid, Guid> Parents()
    {
        if (neededBy.Count > 0)
        {
            return neededBy;
        }

        var shipped = Shipped.Select(static f => f.Id).ToHashSet();
        var queue = new Queue<Guid>();
        var roots = contents.Values.SelectMany(static c => c)
            .Where(static x => x.Value is not (AssetPackageWhy.Dependency or AssetPackageWhy.Script))
            .Select(static x => x.Key);
        foreach (var root in roots.Distinct().OrderBy(id => files[id].Path, StringComparer.Ordinal))
        {
            neededBy[root] = Guid.Empty;
            queue.Enqueue(root);
        }

        var scripts = files.Values.Where(static f => !f.Packable).OrderBy(static f => f.Path, StringComparer.Ordinal);
        foreach (var script in scripts)
        {
            neededBy[script.Id] = Guid.Empty;
            queue.Enqueue(script.Id);
        }

        while (queue.TryDequeue(out var parent))
        {
            foreach (var child in files[parent].Uses.Where(shipped.Contains).Order())
            {
                if (neededBy.TryAdd(child, parent))
                {
                    queue.Enqueue(child);
                }
            }
        }

        return neededBy;
    }
}
