namespace Gaya.Plugin.Turian;

sealed partial class AssetPackageModel
{
    /// <summary>The key of the unused files group.</summary>
    public const string UnusedKey = "unused";

    /// <summary>The key of the left out group.</summary>
    public const string LeftOutKey = "out";

    /// <summary>The key of a package's row.</summary>
    public static string PackageKey(string id) => "package/" + id;

    /// <summary>The key of the group of what a package holds only because something needs it.</summary>
    public static string PulledKey(string id) => "pulled/" + id;

    /// <summary>The tree rows, parents before children.</summary>
    /// <param name="search">Part of a path; only matching files and what holds them are listed when set.</param>
    public IReadOnlyList<AssetPackageRow> Rows(string search = "")
    {
        search = search.Trim();
        bool Matches(Guid id) => files[id].Path.Contains(search, StringComparison.OrdinalIgnoreCase);
        var rows = new List<AssetPackageRow>();
        foreach (var package in packages)
        {
            var children = PackageRows(package, contents[package.Id]
                .Where(x => search.Length == 0 || Matches(x.Key)).ToDictionary(), search.Length > 0);
            if (search.Length > 0 && children.Count == 0)
            {
                continue;
            }

            rows.Add(new AssetPackageRow(PackageKey(package.Id), 0, AssetPackageRowKind.Package, package.Id + ".oap",
                children.Count > 0)
            {
                Package = package.Id,
                Count = package.Count,
                Bytes = package.Bytes,
                Estimated = package.Estimated,
            });
            rows.AddRange(children);
        }

        Group(rows, AssetPackageRowKind.Unused, UnusedKey, unused, search);
        Group(rows, AssetPackageRowKind.LeftOut, LeftOutKey, leftOut, search);
        return rows;
    }

    void Group(List<AssetPackageRow> rows, AssetPackageRowKind kind, string key,
        Dictionary<Guid, AssetPackageWhy> held, string search)
    {
        var shown = held.Where(x => files[x.Key].Path.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Value == AssetPackageWhy.Needed).ThenByDescending(x => files[x.Key].Bytes)
            .ToArray();
        if (shown.Length == 0)
        {
            return;
        }

        rows.Add(new AssetPackageRow(key, 0, kind, string.Empty, true)
        {
            Section = kind,
            Count = shown.Length,
            Bytes = shown.Sum(x => files[x.Key].Bytes),
            Estimated = shown.Any(x => files[x.Key].Estimated),
        });
        var names = Ambiguous(shown.Select(static x => x.Key));
        rows.AddRange(shown.Select(x => FileRow($"{key}/{x.Key:N}", 1, x.Key, x.Value, names) with { Section = kind }));
    }

    List<AssetPackageRow> PackageRows(AssetPackageInfo package, Dictionary<Guid, AssetPackageWhy> held, bool searching)
    {
        var rows = new List<AssetPackageRow>();
        var names = Ambiguous(held.Keys);
        var listed = new HashSet<Guid>();
        AssetPackageRow Row(string key, int depth, Guid id, AssetPackageWhy why) =>
            FileRow(key, depth, id, why, names) with { Package = package.Id };
        IEnumerable<Guid> Sorted(Func<AssetPackageWhy, bool> wanted) => held.Where(x => wanted(x.Value))
            .Select(static x => x.Key).OrderBy(id => files[id].Name, StringComparer.OrdinalIgnoreCase);
        void Files(IEnumerable<Guid> ids)
        {
            foreach (var id in ids.Where(listed.Add))
            {
                rows.Add(Row($"file/{package.Id}/{id:N}", 1, id, held[id]));
            }
        }

        Files(Sorted(static why => why == AssetPackageWhy.Assigned));
        var folders = package.Definition.Folders.Select(folder => (Kind: AssetPackageRowKind.FolderRule, Rule: folder,
            Key: $"folder/{package.Id}/{folder}",
            Match: (Func<Guid, bool>)(id => files[id].Path.StartsWith(folder + "/", StringComparison.Ordinal))));
        var labelRules = package.Definition.Labels.Select(label => (Kind: AssetPackageRowKind.LabelRule, Rule: label,
            Key: $"label/{package.Id}/{label}", Match: (Func<Guid, bool>)(id => labels[id].Contains(label))));
        foreach (var rule in folders.Concat(labelRules))
        {
            var matched = held.Keys.Where(rule.Match).Where(id => !listed.Contains(id))
                .OrderBy(id => files[id].Name, StringComparer.OrdinalIgnoreCase).ToArray();
            if (searching && matched.Length == 0)
            {
                continue;
            }

            rows.Add(new AssetPackageRow(rule.Key, 1, rule.Kind, rule.Rule, matched.Length > 0)
            {
                Package = package.Id,
                Count = matched.Length,
                Bytes = matched.Sum(id => files[id].Bytes),
                Estimated = matched.Any(id => files[id].Estimated),
            });
            foreach (var id in matched)
            {
                listed.Add(id);
                rows.Add(Row($"{rule.Key}/{id:N}", 2, id, held[id]));
            }
        }

        Files(Sorted(static why => why is AssetPackageWhy.Startup or AssetPackageWhy.Always));
        Files(Sorted(static why => why is AssetPackageWhy.Script or AssetPackageWhy.Folder or AssetPackageWhy.Label));

        var pulled = held.Keys.Where(id => !listed.Contains(id)).OrderByDescending(id => files[id].Bytes).ToArray();
        if (pulled.Length == 0)
        {
            return rows;
        }

        var parents = Parents();
        rows.Add(new AssetPackageRow(PulledKey(package.Id), 1, AssetPackageRowKind.Pulled, string.Empty, true)
        {
            Package = package.Id,
            Count = pulled.Length,
            Bytes = pulled.Sum(id => files[id].Bytes),
            Estimated = pulled.Any(id => files[id].Estimated),
        });
        rows.AddRange(pulled.Select(id => Row($"file/{package.Id}/{id:N}", 2, id, held[id]) with
        {
            NeededBy = parents.GetValueOrDefault(id),
        }));
        return rows;
    }

    // File names shared by two listed files also show their folder.
    HashSet<string> Ambiguous(IEnumerable<Guid> ids) => ids.GroupBy(id => files[id].Name, StringComparer.Ordinal)
        .Where(static g => g.Count() > 1).Select(static g => g.Key).ToHashSet(StringComparer.Ordinal);

    AssetPackageRow FileRow(string key, int depth, Guid id, AssetPackageWhy why, HashSet<string> ambiguous)
    {
        var file = files[id];
        var name = ambiguous.Contains(file.Name) ? $"{file.Name} ({Path.GetFileName(file.Folder)})" : file.Name;
        return new AssetPackageRow(key, depth, AssetPackageRowKind.File, name, false)
        {
            File = id,
            Why = why,
            Bytes = file.Bytes,
            Estimated = file.Estimated,
        };
    }

    /// <summary>A size as people read it, marked when estimated.</summary>
    public static string Size(long bytes, bool estimated = false)
    {
        var size = bytes switch
        {
            >= 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024d * 1024d):0.#} MiB"),
            >= 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024d:0.#} KiB"),
            _ => $"{bytes} B",
        };
        return estimated ? "~" + size : size;
    }
}
