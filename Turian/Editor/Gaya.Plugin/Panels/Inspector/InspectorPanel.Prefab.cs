namespace Gaya.Plugin.Turian;

sealed partial class InspectorPanel
{
    /// <summary>
    /// Draws a field of the selected node, marked when a prefab instance overrides it; right-clicking a marked field
    /// offers to revert it or apply it to the prefab.
    /// </summary>
    void DrawField(Gui gui, FormField field, string id, Action draw)
    {
        var member = field.CollectionMember ?? field.Name;
        var bindings = BindingsOf(field);
        // A nested object's fields are decorated too, and keep the mark of the field that holds them.
        var outer = fieldOverridden;
        fieldOverridden = outer || IsMarked(field, member, bindings);
        try
        {
            using (gui.Node(-1, -1, $"{id}/prefab").ExpandWidth().Direction(Axis.Vertical).Gap(2f).Enter())
            {
                if (fieldOverridden && gui.Pass == Pass.Pass2Render && field.Target is IdObject target
                    && gui.GetInteractable().OnClick(MouseButton.Right))
                {
                    OpenOverrideMenu(gui, menu =>
                    {
                        menu.Item(T("Revert"), () => Edited(prefabOperations.RevertMember(target, member)));
                        menu.Item(T("Apply to Prefab"), () => Edited(prefabOperations.ApplyMember(target, member)),
                            enabled: prefabOperations.CanApply(target));
                    });
                }

                draw();
                DecorateProperty(gui, bindings);
            }
        }
        finally
        {
            fieldOverridden = outer;
        }
    }

    void OnAssetAltered(Asset asset) => overrides.Invalidate();

    /// <summary>
    /// The prefab bar of an instance root: which prefab it comes from, a way into prefab mode, and Revert All / Apply
    /// All once the instance differs from its prefab.
    /// </summary>
    void RenderPrefabBar(Gui gui, Node instance)
    {
        var differs = overrides.Diff is { IsEmpty: false };
        var prefabId = instance.PrefabInstance?.Source.AssetId ?? Guid.Empty;
        var name = database.TryGetAsset(prefabId, out var record) && record is not null
            ? Path.GetFileNameWithoutExtension(record.SourceRelativePath)
            : T("Missing Prefab");

        using (gui.Node(-1, Theme.Scale(26f), "inspector/prefab").ExpandWidth().Direction(Axis.Horizontal)
                   .Padding(6, 3).Gap(6f).AlignContentY(0.5f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(Theme.Panel, 3);
            }

            gui.ThemedIcon(Icons.PrefabInstance, Theme.Text(12));
            gui.DrawText(name, Theme.Text(12), Theme.Ink, centerInRect: false);
            using (gui.Node().Expand().Enter()) { }

            if (TextButton(gui, T("Open"), "inspector/prefab/open", record is not null))
            {
                OpenPrefabOf(instance, record!);
            }

            if (TextButton(gui, T("Revert All"), "inspector/prefab/revert", differs))
            {
                prefabOperations.RevertAll(instance);
                Edited(true);
            }

            if (TextButton(gui, T("Apply All"), "inspector/prefab/apply",
                    differs && prefabOperations.CanApply(instance)))
            {
                Edited(prefabOperations.ApplyAll(instance));
            }
        }
    }

    // A model's imported prefab has no editable document, so Open shows the model it came from.
    void OpenPrefabOf(Node instance, AssetRecord record)
    {
        if (record.ParentAssetId != Guid.Empty)
        {
            reveal.Reveal(record.ParentAssetId);
        }
        else
        {
            prefabStage.OpenPrefab(instance);
        }
    }

    /// <summary>
    /// A component's menu: moving it among the node's components, then its prefab overrides. A component a prefab
    /// provides keeps the prefab's order, as in Unity.
    /// </summary>
    void OpenComponentMenu(Gui gui, Component component)
    {
        var added = overrides.IsAdded(component);
        var prefabOwned = overrides.InstanceRoot is not null && !added;
        var overridden = !added && overrides.Diff?.HasOverrides(component.Id) == true;
        var index = component.Node?.Components.IndexOf(component) ?? -1;
        var count = component.Node?.Components.Count ?? 0;

        OpenOverrideMenu(gui, menu =>
        {
            menu.Item(T("Move Up"), () => MoveComponent(component, up: true), enabled: !prefabOwned && index > 0);
            menu.Item(T("Move Down"), () => MoveComponent(component, up: false),
                enabled: !prefabOwned && index >= 0 && index < count - 1);
            menu.Separator();
            BuildComponentClipboardMenu(menu, component);
            BuildComponentPrefabMenu(menu, component, added, overridden);
        });
    }

    void BuildComponentPrefabMenu(FlyoutBuilder menu, Component component, bool added, bool overridden)
    {
        if (!added && !overridden)
        {
            return;
        }

        menu.Separator();
        menu.Item(added ? T("Remove Added Component") : T("Revert Component"), () =>
        {
            prefabOperations.RevertComponent(component);
            Edited(true);
        });
        if (!added)
        {
            menu.Item(T("Apply Component to Prefab"), () =>
            {
                prefabOperations.ApplyComponent(component);
                Edited(true);
            }, enabled: prefabOperations.CanApply(component));
        }
    }

    void BuildComponentClipboardMenu(FlyoutBuilder menu, Component component)
    {
        var copied = ReadClipboardComponent();
        menu.Item(T("Copy Component"), () => CopyComponent(component));
        menu.Item(T("Paste Component Values"), () => PasteComponentValues(component, copied),
            enabled: copied?.GetType() == component.GetType());
        menu.Item(T("Paste Component as New"), () => PasteComponentAsNew(copied), enabled: copied is not null);
    }

    void OpenOverrideMenu(Gui gui, Action<FlyoutBuilder> build)
    {
        overrideMenu = build;
        overrideMenuAt = gui.Input.MousePosition;
        overrideMenuOpen = true;
    }

    // An override action changes values outside the form, so the marks are compared again.
    void Edited(bool changed)
    {
        if (changed)
        {
            overrides.Invalidate();
        }
    }
}
