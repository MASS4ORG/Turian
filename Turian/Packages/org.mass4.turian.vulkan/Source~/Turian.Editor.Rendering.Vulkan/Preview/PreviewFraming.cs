namespace Turian.Editor.Core;

/// <summary>Aims a preview viewer at its awake scene.</summary>
public static class PreviewFraming
{
    /// <summary>Frames the posed bounds of a rigged scene, else the bounds the provider reported.</summary>
    /// <param name="viewer">The viewer that renders the scene.</param>
    /// <param name="scene">The scene, already initialized.</param>
    public static void Frame(SceneViewerService viewer, AssetPreviewScene scene)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var posed = ModelAnimationPreview.PosedBounds(scene.Root);
        var bounds = posed.IsEmpty ? scene.Bounds : posed;
        viewer.FrameBounds(bounds);

        // Models come in metres or centimetres; a near plane that follows the distance keeps the depth precision.
        viewer.Camera.NearPlane = Vector3.Distance(viewer.Camera.Position, bounds.Center) * 0.01f;
    }
}
