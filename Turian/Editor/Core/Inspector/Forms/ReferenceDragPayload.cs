namespace Turian.Editor.Core;

/// <summary>
/// What a draggable asset or scene row carries. The id alone is enough: a reference field validates
/// it against the registry its own kind names, so a node dropped on an asset field is rejected
/// without the payload having to say which it is.
/// </summary>
/// <param name="Id">The asset or node id.</param>
/// <param name="Name">Display name, for the drag ghost and for logging.</param>
/// <param name="AssetPath">The dragged file or folder, for drops that copy or move it; null for a scene row.</param>
/// <param name="IsDirectory">Whether <paramref name="AssetPath"/> is a folder, which has no id of its own.</param>
[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
public readonly record struct ReferenceDragPayload(Guid Id, string Name, string? AssetPath = null, bool IsDirectory = false)
{
    /// <summary>All asset entries carried by a browser drag; the first entry also fills the reference slot payload.</summary>
    public IReadOnlyList<AssetEntry> Entries { get; init; } = [];
}
