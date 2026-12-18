namespace Turian.Engine.Core;

/// <summary>
/// Represents information about a frame in a rendering context.
/// </summary>
[PublicAPI]
public struct FrameInfo
{
    /// <summary>
    /// Gets or sets the index of the frame.
    /// </summary>
    public int FrameIndex { get; set; }

    /// <summary>
    /// Gets or sets the time taken to render the frame in seconds.
    /// </summary>
    public float FrameTime { get; set; }

    /// <summary>
    /// Gets or sets the command buffer associated with the frame.
    /// </summary>
    public CommandBuffer CommandBuffer { get; set; }

    /// <summary>
    /// Gets or sets the camera used for rendering the frame.
    /// </summary>
    public ICamera Camera { get; set; }

    /// <summary>
    /// Gets or sets the global descriptor set used for the frame.
    /// </summary>
    public DescriptorSet GlobalDescriptorSet { get; set; }

    /// <summary>
    /// Gets or sets the root of the hierarchy the frame draws, itself included.
    /// </summary>
    public Node Root { get; set; }

    /// <summary>Optional per-frame filter for scene nodes.</summary>
    public Func<Node, bool>? NodeFilter { get; set; }

    /// <summary>Optional extra hierarchy drawn with the scene, such as an editor preview.</summary>
    public Node? ExtraRoot { get; set; }

    /// <summary>Optional render-time material swap, such as an editor drag preview.</summary>
    public MaterialOverride? MaterialOverride { get; set; }

    /// <summary>Gets or sets the width of the framebuffer in pixels.</summary>
    public uint ViewportWidth { get; set; }

    /// <summary>Gets or sets the height of the framebuffer in pixels.</summary>
    public uint ViewportHeight { get; set; }
}
