namespace Turian.Editor.Core;

/// <summary>
/// Saves edits to authored assets — data assets, materials, project settings — without an Apply step.
/// An edit is written once the user pauses, so dragging a value does not rewrite the file
/// every frame. Import settings are not saved here: applying them reimports the file, so they keep Apply and Revert.
/// <para>A data asset whose file something else wrote is read again, or, with unsaved edits, is in conflict: it is
/// written only by <see cref="Overwrite"/> and read again by <see cref="Reload"/>.</para>
/// </summary>
/// <param name="inspections">Writes an edited asset back and reimports it.</param>
/// <param name="settleTime">How long edits must pause before they are written. Defaults to half a second.</param>
/// <param name="undo">Loses the steps of an asset that is read again.</param>
[InternalService(InternalServiceLifetime.Singleton)]
public sealed class AssetAutoSave(
    AssetInspectionService inspections, TimeSpan? settleTime = null, UndoService? undo = null)
{
    internal const string ChangedOnDisk = "The file changed on disk.";

    readonly TimeSpan settle = settleTime ?? TimeSpan.FromMilliseconds(500);
    readonly Dictionary<string, AssetInspection> pending = new(StringComparer.Ordinal);

    // Edits the writer refused, such as ones failing validation; kept as unsaved work and retried only on a forced flush.
    readonly Dictionary<string, AssetInspection> rejected = new(StringComparer.Ordinal);
    readonly HashSet<string> conflicts = new(StringComparer.Ordinal);
    readonly Stopwatch sinceChange = new();

    /// <summary>Whether an edit is waiting to be written, including one the writer refused.</summary>
    public bool HasPending => pending.Count > 0 || rejected.Count > 0;

    /// <summary>Absolute paths of the assets whose latest edit could not be written.</summary>
    public IReadOnlyCollection<string> Rejected => rejected.Keys;

    /// <summary>Why the unsaved edits of an asset and its file disagree, or null when they do not.</summary>
    /// <param name="path">Absolute path of the asset file.</param>
    /// <returns>The reason, or null.</returns>
    public string? ConflictOf(string? path) => path is not null && conflicts.Contains(path) ? ChangedOnDisk : null;

    /// <summary>The conflicted asset of a file, or null.</summary>
    internal AssetInspection? Conflicted(string? path) =>
        path is not null && conflicts.Contains(path) ? rejected.GetValueOrDefault(path) : null;

    /// <summary>Notes an edit to an inspected asset; import settings are ignored.</summary>
    /// <param name="inspection">The inspection whose target was edited.</param>
    public void MarkChanged(AssetInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);

        if (!inspection.IsPayload)
        {
            return;
        }

        rejected.Remove(inspection.AbsolutePath);
        pending[inspection.AbsolutePath] = inspection;
        sinceChange.Restart();
    }

    /// <summary>Forgets the pending edits without writing them, when the user chooses not to save.</summary>
    public void Discard()
    {
        pending.Clear();
        rejected.Clear();
        conflicts.Clear();
    }

    /// <summary>Writes a conflicted asset's edits over its file.</summary>
    /// <param name="inspection">The conflicted asset.</param>
    public void Overwrite(AssetInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);

        var path = inspection.AbsolutePath;
        conflicts.Remove(path);
        pending.Remove(path);
        rejected.Remove(path);
        inspections.Accept(inspection);
        Write(new(StringComparer.Ordinal) { [path] = inspection });
    }

    /// <summary>Drops an asset's unsaved edits and undo steps and reads its file again.</summary>
    /// <param name="inspection">The asset to read.</param>
    public void Reload(AssetInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);

        var path = inspection.AbsolutePath;
        conflicts.Remove(path);
        pending.Remove(path);
        rejected.Remove(path);
        if (inspections.Reload(inspection))
        {
            undo?.Drop(inspection.Metadata.Id);
        }
    }

    /// <summary>
    /// Writes the pending edits once they have settled. The studio calls it once a frame; an edit the writer refuses
    /// stays unsaved and is tried again only by a forced flush, so it is not rewritten every frame.
    /// </summary>
    /// <param name="force">Writes them now, refused edits included, such as before Play or when the studio closes.</param>
    /// <returns>False when an edit is still unwritten afterwards.</returns>
    public bool Flush(bool force = false)
    {
        CheckFiles();

        if (pending.Count > 0 && (force || sinceChange.Elapsed >= settle))
        {
            Write(pending);
        }

        if (force && rejected.Count > 0)
        {
            Write(rejected);
        }

        return !HasPending;
    }

    void CheckFiles()
    {
        foreach (var inspection in inspections.ChangedOnDisk())
        {
            var path = inspection.AbsolutePath;
            if (pending.Remove(path, out var edit))
            {
                rejected[path] = edit;
            }

            if (!rejected.ContainsKey(path))
            {
                Reload(inspection);
            }
            else if (conflicts.Add(path))
            {
                Log.Logger.LogWarning("{Path} changed on disk and has unsaved edits; it is not overwritten", path);
            }
        }
    }

    void Write(Dictionary<string, AssetInspection> edits)
    {
        var saving = edits.Values.ToList();
        edits.Clear();
        foreach (var inspection in saving)
        {
            if (!inspections.Apply(inspection))
            {
                rejected[inspection.AbsolutePath] = inspection;
            }
        }
    }
}
