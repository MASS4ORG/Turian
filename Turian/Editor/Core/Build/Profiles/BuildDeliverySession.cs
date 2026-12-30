namespace Turian.Editor.Core;

/// <summary>
/// Reads and edits the delivery policy of the project's build profiles for every window showing it, each edit saved at
/// once as one undo step. Used from the UI thread.
/// </summary>
[InternalService(InternalServiceLifetime.Singleton)]
[PublicAPI]
public sealed class BuildDeliverySession : IDisposable
{
    readonly SettingsService settings;
    readonly AssetInspectionService inspections;
    readonly AssetAutoSave autoSave;
    readonly UndoService undo;

    /// <summary>Follows the undo history, so a restored profile is saved and announced.</summary>
    public BuildDeliverySession(SettingsService settings, AssetInspectionService inspections, AssetAutoSave autoSave,
        UndoService undo)
    {
        this.settings = settings;
        this.inspections = inspections;
        this.autoSave = autoSave;
        this.undo = undo;
        undo.AssetRestored += OnAssetRestored;
    }

    /// <summary>Raised after an edit, and after undo or redo restored a build profile.</summary>
    public event Action? Changed;

    /// <summary>Increases with every <see cref="Changed"/>.</summary>
    public int Version { get; private set; }

    /// <summary>A profile another window asks the packages window to show; that window takes it.</summary>
    public Guid? RequestedProfile { get; set; }

    /// <summary>The saved policy of a profile; null when it has none or the profile is not in the project.</summary>
    public BuildDelivery? Read(Guid profileId) => Listing(profileId)?.Profile.Profile.Delivery;

    /// <summary>Applies one change to a profile's policy, creating the policy when it has none.</summary>
    /// <param name="profileId">The profile's asset id.</param>
    /// <param name="label">The undo step's name.</param>
    /// <param name="change">The edit; when it throws, nothing changes.</param>
    /// <returns>False when the profile cannot be written.</returns>
    public bool Edit(Guid profileId, string label, Action<BuildDelivery> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        autoSave.Flush(force: true);
        undo.Flush();
        if (Listing(profileId)?.Profile.Path is not { } path ||
            inspections.Inspect(path) is not { IsPayload: true, Target: BuildProfile profile } inspection)
        {
            return false;
        }

        var delivery = profile.Delivery is { } current
            ? JsonSerializer.Deserialize<BuildDelivery>(JsonSerializer.Serialize(current))!
            : new BuildDelivery();
        change(delivery);

        undo.RecordInspections([inspection], label);
        profile.Delivery = delivery;
        undo.MarkAltered();
        autoSave.MarkChanged(inspection);
        undo.Flush();
        autoSave.Flush(force: true);
        var saved = !autoSave.Rejected.Contains(inspection.AbsolutePath);
        Announce();
        return saved;
    }

    BuildProfileListing? Listing(Guid profileId) => settings.Settings is { } project
        ? BuildProfiles.List(project).FirstOrDefault(p => p.Id == profileId)
        : null;

    void OnAssetRestored(AssetInspection inspection)
    {
        if (inspection.Target is not BuildProfile)
        {
            return;
        }

        autoSave.MarkChanged(inspection);
        autoSave.Flush(force: true);
        Announce();
    }

    void Announce()
    {
        Version++;
        Changed?.Invoke();
    }

    /// <inheritdoc />
    public void Dispose() => undo.AssetRestored -= OnAssetRestored;
}
