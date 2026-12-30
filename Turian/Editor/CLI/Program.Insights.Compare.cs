namespace Turian.Editor.CLI;

public static partial class Program
{
    static Command CompareInsightsCommand()
    {
        var firstPath = new Argument<FileInfo>("a") { Description = "Earlier build manifest" };
        var secondPath = new Argument<FileInfo>("b") { Description = "Later build manifest" };
        var format = new Option<string>("--format") { DefaultValueFactory = static _ => "text" };
        var cmd = new Command("compare", "Compare two build manifests") { firstPath, secondPath, format };
        cmd.SetAction(result =>
        {
            var first = BuildManifest.Load(Path.GetFullPath(result.GetValue(firstPath)!.FullName));
            var second = BuildManifest.Load(Path.GetFullPath(result.GetValue(secondPath)!.FullName));
            var comparison = CompareManifests(first, second);
            var selectedFormat = result.GetValue(format);
            if (selectedFormat == "json")
            {
                Console.WriteLine(JsonSerializer.Serialize(comparison, InsightJsonOptions));
            }
            else if (selectedFormat == "text")
            {
                PrintManifestComparison(comparison);
            }
            else
            {
                throw new ArgumentException("Format must be text or json");
            }

            return 0;
        });
        return cmd;
    }

    static ManifestComparison CompareManifests(BuildManifest first, BuildManifest second)
    {
        var before = first.Assets.ToDictionary(static asset => asset.Id);
        var after = second.Assets.ToDictionary(static asset => asset.Id);
        var removed = before.Values.Where(asset => !after.ContainsKey(asset.Id))
            .OrderBy(static asset => asset.Id).ToArray();
        var added = after.Values.Where(asset => !before.ContainsKey(asset.Id))
            .OrderBy(static asset => asset.Id).ToArray();
        var possibleRenames = FindPossibleRenames(removed, added);
        var renamedFrom = possibleRenames.Select(static item => item.From.Id).ToHashSet();
        var renamedTo = possibleRenames.Select(static item => item.To.Id).ToHashSet();
        var changed = before.Values.Where(asset => after.TryGetValue(asset.Id, out var current) &&
                (!string.Equals(asset.ContentDigest, current.ContentDigest, StringComparison.OrdinalIgnoreCase) ||
                 asset.RawBytes != current.RawBytes || PackageAssetBytes(asset) != PackageAssetBytes(current)))
            .Select(asset => CreateAssetDelta(asset, after[asset.Id]))
            .OrderByDescending(static item => Math.Abs(item.PackagedBytesDelta))
            .ThenBy(static item => item.Id).ToArray();
        var dependencies = new List<ManifestDependencyDelta>();
        foreach (var asset in before.Values.Where(asset => after.ContainsKey(asset.Id)).OrderBy(static item => item.Id))
        {
            var current = after[asset.Id];
            var oldEdges = asset.DirectDependencies.ToHashSet();
            var newEdges = current.DirectDependencies.ToHashSet();
            var addedEdges = newEdges.Except(oldEdges).Order().ToArray();
            var removedEdges = oldEdges.Except(newEdges).Order().ToArray();
            var oldOap = asset.OapDependencies.ToHashSet();
            var newOap = current.OapDependencies.ToHashSet();
            var addedOap = newOap.Except(oldOap).Order().ToArray();
            var removedOap = oldOap.Except(newOap).Order().ToArray();
            if (addedEdges.Length > 0 || removedEdges.Length > 0 || addedOap.Length > 0 || removedOap.Length > 0)
            {
                dependencies.Add(new ManifestDependencyDelta(asset.Id, addedEdges, removedEdges, addedOap, removedOap));
            }
        }
        var moves = before.Values.Where(asset => after.TryGetValue(asset.Id, out var current) &&
                !asset.Packages.Order(StringComparer.Ordinal)
                    .SequenceEqual(current.Packages.Order(StringComparer.Ordinal)))
            .Select(asset => new ManifestPackageMove(asset.Id, asset.ProjectRelativePath,
                [.. asset.Packages.Order(StringComparer.Ordinal)],
                [.. after[asset.Id].Packages.Order(StringComparer.Ordinal)],
                PackageAssetBytes(asset), PackageAssetBytes(after[asset.Id])))
            .OrderBy(static item => item.AssetId).ToArray();
        var packageDeltas = ComparePackages(first.Packages, second.Packages);
        var beforeArchiveBytes = first.Packages.Sum(static package => package.TotalPackagedBytes);
        var afterArchiveBytes = second.Packages.Sum(static package => package.TotalPackagedBytes);
        var beforeAssetBytes = first.Assets.Sum(PackageAssetBytes);
        var afterAssetBytes = second.Assets.Sum(PackageAssetBytes);
        var beforeOverheadBytes = beforeArchiveBytes - beforeAssetBytes;
        var afterOverheadBytes = afterArchiveBytes - afterAssetBytes;
        return new ManifestComparison(
            new ManifestMetadata(first.EngineVersion, first.ProfileId, first.SourceRevision),
            new ManifestMetadata(second.EngineVersion, second.ProfileId, second.SourceRevision),
            first.ProfileId != second.ProfileId,
            [.. added.Where(asset => !renamedTo.Contains(asset.Id)).Select(CreateAssetSummary)
                .OrderBy(static item => item.Id)],
            [.. removed.Where(asset => !renamedFrom.Contains(asset.Id)).Select(CreateAssetSummary)
                .OrderBy(static item => item.Id)],
            [.. changed],
            possibleRenames,
            packageDeltas,
            moves,
            [.. dependencies],
            new ManifestSizeDelta(afterArchiveBytes - beforeArchiveBytes, afterAssetBytes - beforeAssetBytes,
                beforeOverheadBytes, afterOverheadBytes, afterOverheadBytes - beforeOverheadBytes));
    }

    static ManifestPossibleRename[] FindPossibleRenames(BuildManifestAsset[] removed, BuildManifestAsset[] added)
    {
        var available = added.Where(static asset => asset.ContentDigest.Length > 0)
            .GroupBy(static asset => (asset.ContentDigest.ToUpperInvariant(), asset.RawBytes))
            .ToDictionary(static group => group.Key, static group => group.OrderBy(static asset => asset.Id).ToList());
        var result = new List<ManifestPossibleRename>();
        foreach (var oldAsset in removed.OrderBy(static asset => asset.Id))
        {
            if (oldAsset.ContentDigest.Length == 0 ||
                !available.TryGetValue((oldAsset.ContentDigest.ToUpperInvariant(), oldAsset.RawBytes),
                    out var candidates))
            {
                continue;
            }

            var matchIndex = candidates.FindIndex(candidate => !string.Equals(candidate.ProjectRelativePath,
                oldAsset.ProjectRelativePath, StringComparison.Ordinal));
            if (matchIndex < 0)
            {
                continue;
            }

            var newAsset = candidates[matchIndex];
            candidates.RemoveAt(matchIndex);
            result.Add(new ManifestPossibleRename(CreateAssetSummary(oldAsset), CreateAssetSummary(newAsset)));
        }

        return [.. result];
    }

    static ManifestPackageDelta[] ComparePackages(List<BuildManifestPackage> first, List<BuildManifestPackage> second)
    {
        var before = first.ToDictionary(static package => package.PackageId, StringComparer.Ordinal);
        var after = second.ToDictionary(static package => package.PackageId, StringComparer.Ordinal);
        return [.. before.Keys.Union(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(id =>
        {
            before.TryGetValue(id, out var oldPackage);
            after.TryGetValue(id, out var newPackage);
            return new ManifestPackageDelta(id, oldPackage?.FileName, newPackage?.FileName,
                oldPackage?.TotalPackagedBytes ?? 0, newPackage?.TotalPackagedBytes ?? 0,
                (newPackage?.TotalPackagedBytes ?? 0) - (oldPackage?.TotalPackagedBytes ?? 0),
                oldPackage is null ? "added" : newPackage is null ? "removed" : "present");
        })];
    }

    static ManifestAssetDelta CreateAssetDelta(BuildManifestAsset oldAsset, BuildManifestAsset newAsset) =>
        new(oldAsset.Id, newAsset.ProjectRelativePath, oldAsset.ContentDigest, newAsset.ContentDigest,
            oldAsset.RawBytes, newAsset.RawBytes, PackageAssetBytes(oldAsset), PackageAssetBytes(newAsset),
            PackageAssetBytes(newAsset) - PackageAssetBytes(oldAsset),
            !string.Equals(oldAsset.ContentDigest, newAsset.ContentDigest, StringComparison.OrdinalIgnoreCase),
            oldAsset.RawBytes != newAsset.RawBytes, PackageAssetBytes(oldAsset) != PackageAssetBytes(newAsset));

    static ManifestAssetSummary CreateAssetSummary(BuildManifestAsset asset) =>
        new(asset.Id, asset.ProjectRelativePath, asset.AssetType, asset.ContentDigest, asset.RawBytes,
            PackageAssetBytes(asset), [.. asset.Packages.Order(StringComparer.Ordinal)]);

    static long PackageAssetBytes(BuildManifestAsset asset) => asset.Packages.Count == 0 ? 0
        : asset.PackageMetrics is { Count: > 0 } metrics ? metrics.Values.Sum() : asset.PackagedBytes;

    static void PrintManifestComparison(ManifestComparison comparison)
    {
        Console.WriteLine($"From: engine {comparison.Before.EngineVersion}; profile {comparison.Before.ProfileId}; " +
            $"revision {comparison.Before.SourceRevision ?? "unknown"}");
        Console.WriteLine($"To:   engine {comparison.After.EngineVersion}; profile {comparison.After.ProfileId}; " +
            $"revision {comparison.After.SourceRevision ?? "unknown"}");
        if (comparison.CrossProfile)
        {
            Console.WriteLine("Cross-profile comparison: asset size deltas include profile or platform effects.");
        }

        Console.WriteLine($"Archive bytes: {comparison.SizeDelta.PackageFileBytes:+#;-#;0} B; " +
            $"asset stored bytes: {comparison.SizeDelta.AssetPackagedBytes:+#;-#;0} B; " +
            $"container overhead: {comparison.SizeDelta.ArchiveOverheadBytesDelta:+#;-#;0} B");
        Console.WriteLine($"Added assets: {comparison.Added.Length}; removed assets: {comparison.Removed.Length}; " +
            $"changed assets: {comparison.Changed.Length}; possible renames: {comparison.PossibleRenames.Length}");
        foreach (var item in comparison.Added)
        {
            Console.WriteLine($"  added {item.Id:D} {item.PackagedBytes} B  {item.ProjectRelativePath}");
        }

        foreach (var item in comparison.Removed)
        {
            Console.WriteLine($"  removed {item.Id:D} {item.PackagedBytes} B  {item.ProjectRelativePath}");
        }
        foreach (var item in comparison.Changed)
        {
            Console.WriteLine($"  changed {item.Id:D} {item.PackagedBytesDelta:+#;-#;0} B  {item.ProjectRelativePath}");
        }

        foreach (var item in comparison.PossibleRenames)
        {
            Console.WriteLine($"  possible-rename {item.From.Id:D} -> {item.To.Id:D}  " +
                $"{item.From.ProjectRelativePath} -> {item.To.ProjectRelativePath}");
        }

        foreach (var item in comparison.PackageDeltas.Where(static item =>
                     item.State != "present" || item.PackageFileBytesDelta != 0))
        {
            Console.WriteLine($"  package {item.State} {item.PackageId} {item.PackageFileBytesDelta:+#;-#;0} B");
        }

        foreach (var item in comparison.PackageMoves)
        {
            Console.WriteLine($"  package-move {item.AssetId:D} {string.Join(",", item.BeforePackages)} -> " +
                $"{string.Join(",", item.AfterPackages)}  {item.ProjectRelativePath}");
        }

        foreach (var item in comparison.DependencyChanges)
        {
            if (item.DirectAdded.Length > 0 || item.DirectRemoved.Length > 0)
            {
                Console.WriteLine($"  project-dependencies {item.AssetId:D} " +
                    $"+[{string.Join(",", item.DirectAdded)}] -[{string.Join(",", item.DirectRemoved)}]");
            }

            if (item.OapAdded.Length > 0 || item.OapRemoved.Length > 0)
            {
                Console.WriteLine($"  oap-dependencies {item.AssetId:D} " +
                    $"+[{string.Join(",", item.OapAdded)}] -[{string.Join(",", item.OapRemoved)}]");
            }
        }
    }

    sealed record ManifestMetadata(string EngineVersion, string ProfileId, string? SourceRevision);
    sealed record ManifestSizeDelta(long PackageFileBytes, long AssetPackagedBytes,
        long BeforeArchiveOverheadBytes, long AfterArchiveOverheadBytes, long ArchiveOverheadBytesDelta);
    sealed record ManifestAssetSummary(Guid Id, string ProjectRelativePath, string AssetType, string ContentDigest,
        long RawBytes, long PackagedBytes, string[] Packages);
    sealed record ManifestAssetDelta(Guid Id, string ProjectRelativePath, string BeforeDigest, string AfterDigest,
        long BeforeRawBytes, long AfterRawBytes, long BeforePackagedBytes, long AfterPackagedBytes,
        long PackagedBytesDelta, bool ContentChanged, bool RawSizeChanged, bool PackagedSizeChanged);
    sealed record ManifestPossibleRename(ManifestAssetSummary From, ManifestAssetSummary To);
    sealed record ManifestPackageDelta(string PackageId, string? BeforeFileName, string? AfterFileName,
        long BeforeBytes, long AfterBytes, long PackageFileBytesDelta, string State);
    sealed record ManifestPackageMove(Guid AssetId, string ProjectRelativePath, string[] BeforePackages,
        string[] AfterPackages, long BeforePackagedBytes, long AfterPackagedBytes);
    sealed record ManifestDependencyDelta(Guid AssetId, Guid[] DirectAdded, Guid[] DirectRemoved,
        Guid[] OapAdded, Guid[] OapRemoved);
    sealed record ManifestComparison(ManifestMetadata Before, ManifestMetadata After, bool CrossProfile,
        ManifestAssetSummary[] Added, ManifestAssetSummary[] Removed, ManifestAssetDelta[] Changed,
        ManifestPossibleRename[] PossibleRenames, ManifestPackageDelta[] PackageDeltas,
        ManifestPackageMove[] PackageMoves, ManifestDependencyDelta[] DependencyChanges, ManifestSizeDelta SizeDelta);
}
