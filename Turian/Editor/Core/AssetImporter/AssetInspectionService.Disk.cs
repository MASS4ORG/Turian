namespace Turian.Editor.Core;

// What Studio last read or wrote of each inspected data asset, which is how a write by anything else is told apart.
public sealed partial class AssetInspectionService
{
    sealed record Disk(string Text, (DateTime, long) Stamp, AssetInspection Inspection);

    readonly Dictionary<string, Disk> disk = new(StringComparer.Ordinal);

    static (DateTime, long) StampOf(string path) =>
        new FileInfo(path) is { Exists: true } file ? (file.LastWriteTimeUtc, file.Length) : default;

    void Remember(AssetInspection inspection, string text) => disk[inspection.AbsolutePath] =
        new(text, StampOf(inspection.AbsolutePath), inspection);

    // The loader shares a payload read earlier, so a first inspection brings it up to the file.
    void Track(AssetInspection inspection)
    {
        if (!disk.ContainsKey(inspection.AbsolutePath))
        {
            _ = Reload(inspection);
        }
    }

    /// <summary>The inspected data assets whose file was changed by something other than this service.</summary>
    internal IReadOnlyList<AssetInspection> ChangedOnDisk()
    {
        List<AssetInspection> changed = [];
        foreach (var (path, known) in disk.ToArray())
        {
            var stamp = StampOf(path);
            if (stamp == default || stamp == known.Stamp || Load(() => File.ReadAllText(path), path) is not { } text)
            {
                continue;
            }

            if (string.Equals(text, known.Text, StringComparison.Ordinal))
            {
                disk[path] = known with { Stamp = stamp };
                continue;
            }

            changed.Add(known.Inspection);
        }

        return changed;
    }

    /// <summary>Reads the file again into the payload every holder of the asset shares.</summary>
    /// <returns>True when the payload's values changed.</returns>
    internal bool Reload(AssetInspection inspection)
    {
        var path = inspection.AbsolutePath;
        if (inspection.Target is not DataAsset target || !File.Exists(path))
        {
            return false;
        }

        var changed = Load(() => ReadInto(inspection, target), path);

        // A file that cannot be read, such as one half written, is tried again when it next changes.
        if (changed is null && disk.TryGetValue(path, out var known))
        {
            disk[path] = known with { Stamp = StampOf(path) };
        }

        return changed == "changed";
    }

    string ReadInto(AssetInspection inspection, DataAsset target)
    {
        var text = File.ReadAllText(inspection.AbsolutePath);
        var bases = new Dictionary<Guid, string?>();
        var fresh = DataAsset.LoadPayload(text, inspection.Metadata.Id, id =>
            bases.TryGetValue(id, out var json) ? json : bases[id] = importer.ReadDataAssetSource(id))
            ?? throw new InvalidDataException("The DataAsset could not be loaded.");
        fresh.Id = target.Id;
        ObjectReferences.ResolveAsync(fresh, loader).GetAwaiter().GetResult();

        var result = "same";
        if (!string.Equals(Serializer.Serialize(fresh), Serializer.Serialize(target), StringComparison.Ordinal))
        {
            target.CopyFrom(fresh);
            result = "changed";
        }

        if (inspection.Variant is not null)
        {
            inspection.Variant = new(text, Serializer.Serialize(target), bases);
        }

        Remember(inspection, text);
        return result;
    }

    /// <summary>Accepts the file as it is now, so the next write replaces it.</summary>
    internal void Accept(AssetInspection inspection)
    {
        if (!File.Exists(inspection.AbsolutePath))
        {
            return;
        }

        var text = File.ReadAllText(inspection.AbsolutePath);
        Remember(inspection, text);

        // A variant's edited overrides are applied onto the new source.
        if (inspection.Variant is { } variant)
        {
            inspection.Variant = variant with
            {
                Source = text,
                Bases = variant.Bases.Keys.ToDictionary(static id => id, importer.ReadDataAssetSource),
            };
        }
    }
}
