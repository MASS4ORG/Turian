namespace Turian.Editor.Core;

/// <summary>Assigns a material to the submesh slots of model components as one undoable step.</summary>
/// <param name="sceneTree">The open scene, marked modified and refreshed after an assignment.</param>
/// <param name="undo">The undo history the assignment is recorded in.</param>
/// <param name="surfaces">Reads how many submeshes a component draws.</param>
public sealed class MaterialAssignment(SceneTreeController sceneTree, UndoService undo, SceneSurfacePicker surfaces)
{
    /// <summary>The undo step's label.</summary>
    public const string Label = "Assign Material";

    /// <summary>The first material of a payload, unless it also carries an asset that becomes a node, which is then placed instead.</summary>
    /// <param name="entries">The dragged Asset Browser entries.</param>
    /// <param name="types">Holds the rules of what assets become.</param>
    /// <param name="panelId">The panel the payload is over.</param>
    public static Guid? FirstMaterial(IReadOnlyList<AssetEntry>? entries, AssetTypeCatalog types, string panelId) =>
        entries is { Count: > 0 } && !entries.Any(entry => types.DropRuleFor<Node>(entry, panelId) is not null)
            && entries.Select(static entry => entry.AssetMetadata).OfType<MaterialAsset>()
                .FirstOrDefault(static material => material.Id != Guid.Empty) is { } first ? first.Id : null;

    /// <summary>Whether <paramref name="node"/> itself carries a model component a material can be assigned to.</summary>
    /// <param name="node">The node to test.</param>
    public static bool CanAssign(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.Components.OfType<ModelComponent>().Any();
    }

    /// <summary>Sets one slot of <paramref name="component"/>, growing its materials with empty entries as needed.</summary>
    /// <param name="component">The model component.</param>
    /// <param name="subMesh">The component-relative submesh index, or -1 for every slot.</param>
    /// <param name="materialId">The material asset.</param>
    public void Assign(ModelComponent component, int subMesh, Guid materialId)
    {
        ArgumentNullException.ThrowIfNull(component);

        undo.RecordObject(component, Label);
        Set(component, subMesh, materialId);
        Changed();
    }

    /// <summary>Sets every slot of every model component on <paramref name="node"/>, not its children.</summary>
    /// <param name="node">The node.</param>
    /// <param name="materialId">The material asset.</param>
    /// <returns>False when the node has no model component, and nothing changed.</returns>
    public bool Assign(Node node, Guid materialId)
    {
        ArgumentNullException.ThrowIfNull(node);

        var models = node.Components.OfType<ModelComponent>().ToArray();
        foreach (var model in models)
        {
            undo.RecordObject(model, Label);
            Set(model, -1, materialId);
        }

        if (models.Length > 0)
        {
            Changed();
        }

        return models.Length > 0;
    }

    void Set(ModelComponent component, int subMesh, Guid materialId)
    {
        var first = Math.Max(subMesh, 0);
        var last = subMesh < 0 ? Math.Max(surfaces.SubMeshCount(component), 1) : subMesh + 1;
        while (component.Materials.Count < last)
        {
            component.Materials.Add(null);
        }

        for (var i = first; i < last; i++)
        {
            component.Materials[i] = new AssetReference<MaterialAsset>(materialId);
        }
    }

    void Changed()
    {
        sceneTree.MarkAssetModified();
        sceneTree.NotifySelectedNodeUpdated();
    }
}
