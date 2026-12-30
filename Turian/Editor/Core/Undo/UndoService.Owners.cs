namespace Turian.Editor.Core;

public sealed partial class UndoService
{
    Guid OwnerOf(IdObject target, Guid fallback) => inspectionOwners.TryGetValue(target, out var owner)
        ? owner : (target is Node or Component ? sceneTree.CurrentAsset?.Id : null) ?? fallback;

    (Dictionary<IdObject, ObjectState> Before, Dictionary<IdObject, ObjectState> After) CaptureChanges()
    {
        var before = new Dictionary<IdObject, ObjectState>(ReferenceEqualityComparer.Instance);
        var after = new Dictionary<IdObject, ObjectState>(ReferenceEqualityComparer.Instance);
        foreach (var (target, previous) in watched)
        {
            var current = ObjectState.Capture(target);
            if (previous.SameAs(current))
            {
                continue;
            }

            before[target] = previous;
            after[target] = current;
        }

        return (before, after);
    }

    void StoreChanges(Dictionary<IdObject, ObjectState> before, Dictionary<IdObject, ObjectState> after,
        Guid owner, string? label, bool explicitStep, bool tookBackBefore)
    {
        foreach (var group in before.Keys.GroupBy(target => OwnerOf(target, owner)))
        {
            var groupBefore = new Dictionary<IdObject, ObjectState>(ReferenceEqualityComparer.Instance);
            var groupAfter = new Dictionary<IdObject, ObjectState>(ReferenceEqualityComparer.Instance);
            foreach (var target in group)
            {
                groupBefore.Add(target, before[target]);
                groupAfter.Add(target, after[target]);
            }

            if (assets.IsReadOnly(group.Key))
            {
                TakeBack(group.Key, groupBefore, report: !tookBackBefore);
                continue;
            }

            StoreStep(new UndoStep(label ?? EditLabel(groupBefore.Keys), group.Key, groupBefore, groupAfter),
                explicitStep);
            Changed?.Invoke();
        }
    }

    void RegisterInspectedAssets()
    {
        foreach (var inspection in inspector.Selection.Objects.OfType<AssetInspection>())
        {
            if (inspection is { IsPayload: true, Target: IdObject target })
            {
                RememberInspection(inspection, target);
            }
        }
    }

    void RememberInspection(AssetInspection inspection, IdObject target)
    {
        if (inspectedAssets.TryGetValue(inspection.Metadata.Id, out var previous)
            && previous.Target is IdObject oldTarget && !ReferenceEquals(oldTarget, target))
        {
            if (oldTarget.GetType() == target.GetType()
                && ObjectState.Capture(oldTarget).SameAs(ObjectState.Capture(target)))
            {
                history.Remap(inspection.Metadata.Id, item => ReferenceEquals(item, oldTarget) ? target : item);
            }
            else
            {
                history.Remove(inspection.Metadata.Id);
                savedAt.Remove(inspection.Metadata.Id);
            }
            inspectionOwners.Remove(oldTarget);
        }
        inspectedAssets[inspection.Metadata.Id] = inspection;
        inspectionOwners[target] = inspection.Metadata.Id;
    }

    void OnAssetClosed(Asset asset)
    {
        history.Remove(asset.Id);
        if (inspectedAssets.Remove(asset.Id, out var inspection) && inspection.Target is IdObject target)
        {
            inspectionOwners.Remove(target);
        }

        savedAt.Remove(asset.Id);
        Changed?.Invoke();
    }

    // An asset read again from disk: its steps would replay onto other values, and so would the watched state.
    internal void Drop(Guid document)
    {
        history.Remove(document);
        savedAt.Remove(document);
        WatchSelection();
        Changed?.Invoke();
    }

    internal void ResetProject()
    {
        history.Clear();
        inspectedAssets.Clear();
        inspectionOwners.Clear();
        savedAt.Clear();
        watched.Clear();
        recorded.Clear();
        recordedLabel = null;
        recordedDocument = null;
        altered = false;
        gestures = 0;
        gestureStep = Guid.Empty;
        tookBack = false;
        Changed?.Invoke();
    }
}
