namespace Gaya.Plugin.Turian;

sealed partial class SceneViewport
{
    bool gizmoOwnsDrag;
    readonly ViewportGesture gesture = new();
    Vector2 pressPosition;
    Vector2 marqueePosition;
    bool marqueeOwnsDrag;
    bool additiveSelection;
    bool toggleSelection;

    void HandleInput(Gui gui, Rect rect)
    {
        if (controller is null || service is null)
        {
            return;
        }

        var input = gui.Input;
        var interactable = gui.GetInteractable();
        var hovered = interactable.OnHover();

        ReadSnapKeys(gui);
        SyncCamera(input);
        var phase = gesture.Update(button => interactable.OnHold(button switch
        {
            ViewportButton.Right => MouseButton.Right,
            ViewportButton.Middle => MouseButton.Middle,
            _ => MouseButton.Left,
        }));
        controller.SetActiveButton(gesture.Active);

        var local = new Vector2(input.MousePosition.X - rect.X, input.MousePosition.Y - rect.Y);
        if (phase == ViewportGesturePhase.Pressed)
        {
            ReadSelectionModifiers(input);
        }
        // A drag from another panel must not light up gizmo handles under the pointer.
        var pointerHovered = hovered && !gui.IsDragging;
        UpdateVertexHover(local, pointerHovered && ActiveTool is null);
        if (!DispatchTool(input, phase, local, pointerHovered))
        {
            DispatchPointer(phase, local, pointerHovered);
        }
        UpdateGizmoCursor(gui, pointerHovered);

        if (hovered && input.MouseWheelDelta != 0f)
        {
            controller.OnWheel(input.MouseWheelDelta);
        }

        if (hovered || gesture.Active is not null)
        {
            HandleKeyboard(gui);
        }
        else
        {
            heldKeys.Clear();
        }
    }

    void ReadSelectionModifiers(IInputHandler input)
    {
        (additiveSelection, toggleSelection) = ViewportSelectionInput.Modifiers(input);
    }

    void UpdateGizmoCursor(Gui gui, bool hovered)
    {
        showGizmoCursor = hovered && !playMode.IsActive && Gizmo.Axis != TransformGizmoAxis.None;
        if (showGizmoCursor)
        {
            gui.RequestPointerMode(PointerMode.Hidden);
        }

        if ((!hovered || ActiveTool is not null) && !gizmoOwnsDrag)
        {
            Gizmo.ClearHover();
        }
    }

    // Pushed every frame rather than wired to a change event: the assignments cost nothing, and an edit made
    // while dragging the view takes effect without leaving the panel.
    void SyncCamera(IInputHandler input)
    {
        service!.ClearColor = new Vector4(cameraSettings.View.EmptySkyColor, 1f);
        service.Camera.CullingMask = cameraSettings.View.VisibleLayers;
        controller!.MoveSpeed = cameraSettings.MoveSpeed;
        controller.LookSensitivity = cameraSettings.LookSensitivity;
        controller.ZoomFraction = cameraSettings.ZoomFraction;
        controller.Camera.FieldOfView = cameraSettings.FieldOfView * MathF.PI / 180f;
        controller.Camera.NearPlane = cameraSettings.NearClip;
        controller.Camera.FarPlane = Math.Max(cameraSettings.FarClip, controller.Camera.NearPlane + 0.01f);
        controller.IsAlt = input.IsKeyDown(KeyboardKey.LeftAlt) || input.IsKeyDown(KeyboardKey.RightAlt);
        controller.IsFast = input.IsKeyDown(KeyboardKey.LeftShift) || input.IsKeyDown(KeyboardKey.RightShift);
        Gizmo.SnapEnabled = SnapActive;
        Gizmo.SnapTranslation = cameraSettings.Tools.TranslationSnap;
        Gizmo.SnapRotation = cameraSettings.Tools.RotationSnap;
        Gizmo.SnapScale = cameraSettings.Tools.ScaleSnap;
        Gizmo.CenterPivot = cameraSettings.Tools.CenterPivot;
    }

    void DispatchPointer(ViewportGesturePhase phase, Vector2 local, bool hovered)
    {
        if (phase == ViewportGesturePhase.Pressed)
        {
            OnPressed(local);
        }
        else if (phase == ViewportGesturePhase.Released)
        {
            OnReleased(local, gesture.Released!.Value);
        }
        else if (phase == ViewportGesturePhase.Dragged)
        {
            OnDragged(local);
        }
        else if (hovered && !playMode.IsActive && ActiveTool is null)
        {
            Gizmo.ProcessPointerMove(local, service!.Camera, ViewportSize);
        }
    }

    /// <summary>
    /// A plain left press goes to the gizmo first; when it takes a handle the camera stays put for the
    /// rest of the gesture.
    /// </summary>
    void OnPressed(Vector2 local)
    {
        pressPosition = local;
        marqueePosition = local;
        gizmoOwnsDrag = false;
        marqueeOwnsDrag = false;

        if (controller!.IsLeftButton && !controller.IsAlt
            && !controller.IsMiddleButton && !controller.IsRightButton && !playMode.IsActive)
        {
            if (ActiveTool is null && !BeginVertexDrag(local))
            {
                Gizmo.ProcessPointerDown(local, service!.Camera, ViewportSize);
            }

            gizmoOwnsDrag = Gizmo.IsDragging;
            marqueeOwnsDrag = !gizmoOwnsDrag;
        }

        if (!gizmoOwnsDrag)
        {
            controller.OnMouseDown(local.X, local.Y);
        }
    }

    void OnDragged(Vector2 local)
    {
        if (gizmoOwnsDrag)
        {
            Gizmo.ProcessPointerMove(local, service!.Camera, ViewportSize);
        }
        else if (marqueeOwnsDrag)
        {
            marqueePosition = local;
        }
        else
        {
            controller!.OnMouseMove(local.X, local.Y);
        }
    }

    /// <summary>
    /// A left press that moved nowhere and drove neither the gizmo nor the camera is a pick. Hitting
    /// nothing clears the selection, which is what <c>Select(null)</c> already means.
    /// </summary>
    void OnReleased(Vector2 local, ViewportButton button)
    {
        if (gizmoOwnsDrag)
        {
            Gizmo.ProcessPointerUp();
            gizmoOwnsDrag = false;
            controller!.OnMouseUp();
            return;
        }

        if (!playMode.IsActive && sceneTree.CurrentSceneRoot is { } root)
        {
            SelectReleased(root, local, button);
        }

        marqueeOwnsDrag = false;
        controller!.OnMouseUp();
    }

    bool IsSelectionClick(Vector2 local, ViewportButton button) => button == ViewportButton.Left
        && !controller!.IsAlt
        && ViewportSelectionInput.IsClick(pressPosition, local);

    void SelectReleased(Node root, Vector2 local, ViewportButton button)
    {
        if (IsSelectionClick(local, button))
        {
            var pick = new ViewportPick(root, local, ViewportSize, ViewportPickSource.Scene,
                additiveSelection, toggleSelection, cameraSettings.Gizmos.ShowOverlay ? uiPresenter : null)
            { CanSelectNode = cameraSettings.View.CanSelect };
            if (pickers?.TryPick(pick) == true)
            {
                return;
            }

            inspector.SelectNode(ScenePicker.Pick(root, service!.Camera, local, ViewportSize, cameraSettings.View,
                ray => pickers?.Raycast(root, ray) ?? []), additiveSelection, toggleSelection);
        }
        else if (marqueeOwnsDrag && button == ViewportButton.Left)
        {
            var selected = SceneMarquee.Pick(root, service!.Camera, pressPosition, local,
                ViewportSize, cameraSettings.View);
            var previous = inspector.SelectedNodes;
            inspector.SelectMany(toggleSelection ? previous.Except(selected).Concat(selected.Except(previous))
                : additiveSelection ? previous.Concat(selected) : selected);
        }
    }

    void HandleKeyboard(Gui gui)
    {
        heldKeys.Clear();
        cameraSettings.Navigation?.Read(gui.Input, heldKeys, gui.Focus.IsTextInputFocused);
    }

    void DrawMarquee(Gui gui, Rect viewport)
    {
        if (!marqueeOwnsDrag || Vector2.DistanceSquared(pressPosition, marqueePosition) <= 16f)
        {
            return;
        }

        var start = Vector2.Clamp(Vector2.Min(pressPosition, marqueePosition), Vector2.Zero, ViewportSize);
        var end = Vector2.Clamp(Vector2.Max(pressPosition, marqueePosition), Vector2.Zero, ViewportSize);
        var rect = new Rect(viewport.X + start.X, viewport.Y + start.Y, end.X - start.X, end.Y - start.Y);
        gui.DrawRect(rect, ThemeTokens.Current.AccentFill);
        gui.DrawRectBorder(rect, ThemeTokens.Current.Accent);
    }
}
