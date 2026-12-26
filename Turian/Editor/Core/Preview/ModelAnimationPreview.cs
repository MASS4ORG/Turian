namespace Turian.Editor.Core;

/// <summary>
/// The playback state of a rigged model's preview: the clips of the model and the animator of its prefab, which
/// starts paused on the first frame of the first clip that has a length.
/// </summary>
public sealed class ModelAnimationPreview
{
    readonly AnimatorComponent animator;
    readonly List<AnimationClipAsset> clips;
    readonly Node root;
    readonly Node? hips;
    Vector3 poseSize;
    float height;

    const int framingSamples = 8;

    ModelAnimationPreview(Node root, AnimatorComponent animator, List<AnimationClipAsset> clips)
    {
        this.root = root;
        this.animator = animator;
        this.clips = clips;
        hips = FindHips(root);
        ClipNames = [.. clips.Select(static clip => clip.Name)];

        // Files often start with a one-frame reference pose.
        Select(Math.Max(0, clips.FindIndex(static clip => clip.Duration > 0)));
    }

    /// <summary>Gets the names of the model's clips, ordered by name.</summary>
    public IReadOnlyList<string> ClipNames { get; }

    /// <summary>Gets the index of the clip on show.</summary>
    public int Selected { get; private set; }

    /// <summary>
    /// Gets the box to frame now: the size of the clip's largest pose, over the character's current horizontal
    /// position, so it stays centred and at one size while it travels.
    /// </summary>
    public Bounds FramingBounds
    {
        get
        {
            var focus = hips?.GlobalTransform.Position ?? PosedBounds(root).Center;
            var centre = new Vector3(focus.X, height, focus.Z);
            return new Bounds(centre - poseSize * 0.5f, centre + poseSize * 0.5f);
        }
    }

    /// <summary>Gets whether <see cref="Advance"/> moves the clip.</summary>
    public bool IsPlaying { get; private set; }

    /// <summary>Gets the playback position in seconds.</summary>
    public float Time => animator.Time;

    /// <summary>Gets the length of the clip on show in seconds.</summary>
    public float Duration => clips[Selected].Duration;

    /// <summary>Gets whether a model is previewed through its prefab: it has a skin or a clip.</summary>
    /// <param name="assets">The database holding the model's child assets.</param>
    /// <param name="modelId">The model asset.</param>
    public static bool IsRigged(AssetDatabase assets, Guid modelId)
    {
        ArgumentNullException.ThrowIfNull(assets);
        return assets.GetChildAssets(modelId)
            .Any(static record => IsOfType<SkinAsset>(record) || IsOfType<AnimationClipAsset>(record));
    }

    /// <summary>Creates the playback state of an awake preview scene.</summary>
    /// <param name="root">The preview scene's root.</param>
    /// <param name="assets">The database holding the model's clips.</param>
    /// <param name="modelId">The model asset.</param>
    /// <returns>The state, or <c>null</c> when the scene has no animator or the model no readable clip.</returns>
    public static ModelAnimationPreview? Create(Node root, AssetDatabase assets, Guid modelId)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(assets);
        if (Components(root).OfType<AnimatorComponent>().FirstOrDefault() is not { } animator)
        {
            return null;
        }

        var clips = assets.GetChildAssets(modelId)
            .Where(IsOfType<AnimationClipAsset>)
            .Select(record => AnimationClipAsset.Resolve(assets, record.AssetId))
            .OfType<AnimationClipAsset>()
            .OrderBy(static clip => clip.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return clips.Count == 0 ? null : new ModelAnimationPreview(root, animator, clips);
    }

    /// <summary>Gets the bounds of an awake rigged preview scene as it is posed now.</summary>
    /// <param name="root">The preview scene's root.</param>
    /// <returns>The bounds in the root's space, or <see cref="Bounds.Empty"/> for a scene without an animator.</returns>
    public static Bounds PosedBounds(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var bounds = Bounds.Empty;
        var components = Components(root).ToList();
        if (!components.OfType<AnimatorComponent>().Any())
        {
            return bounds;
        }

        foreach (var model in components.OfType<ModelComponent>())
        {
            if (model.Node is not { } node)
            {
                continue;
            }

            var local = model is SkinnedModelComponent skinned && skinned.TryBind()
                ? skinned.ComputePosedBounds()
                : ModelBoundsUtility.ComputeLocalBounds(model, loadModels: false, out _);
            bounds = bounds.Encapsulate(ModelBoundsUtility.ToWorldBounds(local, node.GlobalTransform.Matrix4X4()));
        }

        return bounds;
    }

    /// <summary>Shows another clip from its start, still playing if the previous one was.</summary>
    /// <param name="index">An index into <see cref="ClipNames"/>.</param>
    public void Select(int index)
    {
        Selected = Math.Clamp(index, 0, clips.Count - 1);
        animator.Speed = 1f;
        animator.Play(clips[Selected]);
        MeasureClip();
        animator.Loop = true;
        animator.Sample(0);
        if (IsPlaying)
        {
            animator.Resume();
        }
    }

    /// <summary>Starts or pauses playback.</summary>
    public void Toggle()
    {
        IsPlaying = !IsPlaying;
        if (IsPlaying)
        {
            animator.Loop = true;
            animator.Resume();
        }
        else
        {
            animator.Pause();
        }
    }

    /// <summary>Pauses on a time of the clip on show.</summary>
    /// <param name="time">The time in seconds.</param>
    public void Seek(float time)
    {
        IsPlaying = false;

        // A looping clip wraps its own end back to the start.
        animator.Loop = false;
        animator.Sample(time);
    }

    /// <summary>Moves a playing clip by one frame.</summary>
    /// <param name="deltaTime">Seconds since the previous frame.</param>
    public void Advance(float deltaTime)
    {
        if (IsPlaying)
        {
            animator.Advance(deltaTime);
        }
    }

    void MeasureClip()
    {
        // A looping clip wraps its own end back to the start.
        animator.Loop = false;
        var travel = Bounds.Empty;
        poseSize = Vector3.Zero;
        for (var i = 0; i <= framingSamples; i++)
        {
            animator.Sample(Duration * i / framingSamples);
            var pose = PosedBounds(root);
            travel = travel.Encapsulate(pose);
            if (pose.Size.LengthSquared() > poseSize.LengthSquared())
            {
                poseSize = pose.Size;
            }
        }

        // Fixed over the clip, so a jump or a crouch reads as movement.
        height = travel.Center.Y;
    }

    static Node? FindHips(Node root)
    {
        List<Node> nodes = [];
        List<int> parents = [];
        Add(root, -1);
        var bones = HumanoidMapper.Detect([.. nodes.Select(static node => node.Name)], parents);
        return bones.Count == 0 ? null : nodes[bones[(int)HumanoidBone.Hips]];

        void Add(Node node, int parent)
        {
            var index = nodes.Count;
            nodes.Add(node);
            parents.Add(parent);
            foreach (var child in node.Children)
            {
                Add(child, index);
            }
        }
    }

    static bool IsOfType<T>(AssetRecord record) => record.AssetTypeName == typeof(T).FullName;

    static IEnumerable<Component> Components(Node node) =>
        node.Components.Concat(node.Children.SelectMany(Components));
}
