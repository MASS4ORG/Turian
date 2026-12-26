namespace Turian.Editor.Core;

/// <summary>Aims a preview viewer at its awake scene.</summary>
public static class PreviewFraming
{
    /// <summary>Puts the viewer's camera on the default view of the scene.</summary>
    /// <param name="viewer">The viewer that renders the scene.</param>
    /// <param name="scene">The scene, already initialized.</param>
    public static void Frame(SceneViewerService viewer, AssetPreviewScene scene)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var orbit = new PreviewOrbit();
        orbit.Frame(Bounds(scene));
        orbit.Apply(viewer.Camera, (float)viewer.Width / viewer.Height);
    }

    /// <summary>Gets the posed bounds of a rigged scene, else the bounds the provider reported.</summary>
    /// <param name="scene">The scene, already initialized.</param>
    public static Bounds Bounds(AssetPreviewScene scene)
    {
        var posed = ModelAnimationPreview.PosedBounds(scene.Root);
        return posed.IsEmpty ? scene.Bounds : posed;
    }
}
