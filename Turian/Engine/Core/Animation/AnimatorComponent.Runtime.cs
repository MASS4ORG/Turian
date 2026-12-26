namespace Turian.Engine.Core;

public partial class AnimatorComponent
{
    readonly HashSet<Guid> reported = [];
    Layer? current;

    // The clip being faded out; null while fading from the snapshot held in `from`.
    Layer? outgoing;
    bool fading;
    float fadeElapsed;
    float fadeDuration;
    bool engaged;
    bool paused;
    bool chosen;
    bool synced;

    SkeletonAsset? skeleton;
    Node? boundNode;
    Node?[] bound = [];
    AnimationPose? pose;
    AnimationPose? shown;
    AnimationPose? from;

    SkeletonAsset? resolvedSkeleton;
    Guid skeletonId;
    int skeletonVersion;
    Guid clipId;
    int clipVersion;

    /// <summary>The asset database clips and skeletons are read from, or <c>null</c> outside a project.</summary>
    [InjectService(Optional = true), JsonIgnore]
    public AssetDatabase? Assets { get; private set; }

    /// <summary>Gets or sets a skeleton to use instead of resolving <see cref="Skeleton"/>. Never serialized.</summary>
    [JsonIgnore, Hide]
    public SkeletonAsset? SkeletonInstance { get; set; }

    /// <summary>Gets the clip being played, paused or held, or <c>null</c>.</summary>
    [JsonIgnore, Hide]
    public AnimationClipAsset? CurrentClip => current?.Clip;

    /// <summary>Gets a value indicating whether playback is moving forward in time.</summary>
    [JsonIgnore, Hide]
    public bool IsPlaying => engaged && !paused && current is not null && (Loop || !AtEnd(current));

    /// <summary>Gets or sets the current clip's playback position in seconds.</summary>
    [JsonIgnore, Hide]
    public float Time
    {
        get => current?.Time ?? 0;
        set
        {
            if (current is not null)
            {
                current.Time = AnimationSampler.WrapTime(value, current.Clip.Duration, Loop);
            }
        }
    }

    /// <summary>Gets the playback position as a fraction of the clip's length.</summary>
    [JsonIgnore, Hide]
    public float NormalizedTime => current is { Clip.Duration: > 0 } ? current.Time / current.Clip.Duration : 0;

    /// <summary>Starts a clip from its beginning, or from its end when <see cref="Speed"/> is negative.</summary>
    /// <param name="clip">The clip.</param>
    /// <param name="fadeSeconds">How long to blend from the pose on show; zero switches at once.</param>
    public void Play(AnimationClipAsset clip, float fadeSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(clip);
        chosen = true;
        if (fadeSeconds > 0 && engaged && current is not null)
        {
            // Interrupting a fade keeps the pose on show, so nothing jumps.
            if (fading && shown is not null && from is not null)
            {
                from.CopyFrom(shown);
                outgoing = null;
            }
            else
            {
                outgoing = current;
            }

            fading = true;
            fadeElapsed = 0;
            fadeDuration = fadeSeconds;
        }
        else
        {
            EndFade();
        }

        current = new Layer(clip) { Time = Speed < 0 ? clip.Duration : 0 };
        engaged = true;
        paused = false;
    }

    /// <summary>Starts a clip by reference; a missing one is logged and ignored.</summary>
    /// <param name="clip">The clip reference.</param>
    /// <param name="fadeSeconds">How long to blend from the pose on show; zero switches at once.</param>
    public void Play(AssetReference<AnimationClipAsset> clip, float fadeSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (LoadClip(clip.AssetId) is { } loaded)
        {
            Play(loaded, fadeSeconds);
        }
    }

    /// <summary>Blends from the pose on show into a clip.</summary>
    /// <param name="clip">The clip.</param>
    /// <param name="seconds">How long the blend takes.</param>
    public void CrossFade(AnimationClipAsset clip, float seconds) => Play(clip, seconds);

    /// <summary>Blends from the pose on show into a clip given by reference.</summary>
    /// <param name="clip">The clip reference.</param>
    /// <param name="seconds">How long the blend takes.</param>
    public void CrossFade(AssetReference<AnimationClipAsset> clip, float seconds) => Play(clip, seconds);

    /// <summary>Holds the current pose until <see cref="Resume"/>.</summary>
    public void Pause() => paused = true;

    /// <summary>Continues after <see cref="Pause"/>.</summary>
    public void Resume() => paused = false;

    /// <summary>Forgets the clip and leaves the nodes where they are.</summary>
    public void Stop()
    {
        chosen = true;
        engaged = false;
        current = null;
        EndFade();
    }

    /// <summary>Poses the nodes at a time of the current clip and pauses there, for scrubbing.</summary>
    /// <param name="time">The time in seconds.</param>
    public void Sample(float time)
    {
        Sync();
        if (current is null)
        {
            return;
        }

        EndFade();
        engaged = true;
        paused = true;
        Time = time;
        Advance(0);
    }

    /// <summary>Does one frame's work: advances the clips and writes the animated nodes.</summary>
    /// <param name="deltaTime">Seconds since the previous frame.</param>
    public void Advance(float deltaTime)
    {
        Sync();
        if (!engaged || skeleton is null || pose is null || shown is null)
        {
            return;
        }

        pose.Reset(skeleton);
        Evaluate(deltaTime, pose);

        // A node that stopped being driven is written once more, at the rest value the reset gave it.
        for (var i = 0; i < bound.Length; i++)
        {
            if ((pose.Driven[i] || shown.Driven[i]) && bound[i] is { } node)
            {
                node.Transform = pose[i];
            }
        }

        shown.CopyFrom(pose);
    }

    /// <summary>Produces this frame's pose; override it to drive the skeleton from something other than one clip.</summary>
    /// <param name="deltaTime">Seconds since the previous frame.</param>
    /// <param name="pose">The pose at rest, to be filled with its animated nodes marked as driven.</param>
    protected virtual void Evaluate(float deltaTime, AnimationPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (current is null)
        {
            return;
        }

        if (!paused)
        {
            Step(current, deltaTime);
            if (fading)
            {
                fadeElapsed += deltaTime;
                if (outgoing is not null)
                {
                    Step(outgoing, deltaTime);
                }
            }
        }

        Sample(current, pose);
        if (!fading)
        {
            return;
        }

        var weight = fadeElapsed / fadeDuration;
        if (weight >= 1 || from is null)
        {
            EndFade();
            return;
        }

        if (outgoing is not null)
        {
            from.Reset(skeleton!);
            Sample(outgoing, from);
        }

        pose.Blend(from, 1 - weight);
    }

    void EndFade()
    {
        fading = false;
        outgoing = null;
    }

    bool AtEnd(Layer layer) => (Speed > 0 && layer.Time >= layer.Clip.Duration) || (Speed < 0 && layer.Time <= 0);

    void Step(Layer layer, float deltaTime) =>
        layer.Time = AnimationSampler.WrapTime(layer.Time + (deltaTime * Speed), layer.Clip.Duration, Loop);

    void Sample(Layer layer, AnimationPose into)
    {
        if (!ReferenceEquals(layer.Target, skeleton))
        {
            Prepare(layer);
        }

        if (layer.Map is not { } map)
        {
            return;
        }

        if (layer.Source is not { } source)
        {
            AnimationSampler.Sample(layer.Clip, layer.Time, into);
            return;
        }

        source.Reset(layer.SourceSkeleton!);
        AnimationSampler.Sample(layer.Clip, layer.Time, source);
        map.Apply(source, into);
    }

    void Prepare(Layer layer)
    {
        var target = skeleton!;
        var id = layer.Clip.Skeleton?.AssetId ?? Guid.Empty;
        var source = layer.Clip.SkeletonInstance
            ?? (id == Guid.Empty || id == target.Id ? target : LoadSkeleton(id));
        layer.Target = target;
        layer.SourceSkeleton = source;
        layer.Map = source is null ? null : AnimationRetargeter.For(source, target);
        layer.Source = layer.Map is { IsDirect: false } ? new AnimationPose(source!.Names.Count) : null;
    }

    // Picks up changed references, reimports and a new skeleton.
    void Sync()
    {
        var version = Assets is { } assets ? AnimationAssetCache.Of(assets).Version : 0;
        SyncSkeleton(version);
        SyncClip(version);
    }

    void SyncSkeleton(int version)
    {
        var id = Skeleton?.AssetId ?? Guid.Empty;
        if (SkeletonInstance is null && (id != skeletonId || version != skeletonVersion))
        {
            resolvedSkeleton = id == Guid.Empty ? null : LoadSkeleton(id);
            skeletonId = id;
            skeletonVersion = version;
        }

        var wanted = SkeletonInstance ?? resolvedSkeleton;
        if (ReferenceEquals(wanted, skeleton) && ReferenceEquals(Node, boundNode))
        {
            return;
        }

        // shortcut: nodes added under the component afterwards are not picked up; rebind on hierarchy changes if
        // rigs get built at runtime.
        skeleton = wanted;
        boundNode = Node;
        EndFade();
        if (wanted is null || Node is null)
        {
            bound = [];
            pose = shown = from = null;
            return;
        }

        bound = SkeletonBinding.Bind(Node, wanted);
        pose = new AnimationPose(bound.Length);
        shown = new AnimationPose(bound.Length);
        from = new AnimationPose(bound.Length);
    }

    void SyncClip(int version)
    {
        var id = Clip?.AssetId ?? Guid.Empty;
        if (synced && id == clipId && version == clipVersion)
        {
            return;
        }

        var first = !synced;
        var changed = id != clipId;
        synced = true;
        clipId = id;
        clipVersion = version;
        if (first)
        {
            if (!chosen)
            {
                current = LoadClip(id) is { } start
                    ? new Layer(start) { Time = Speed < 0 ? start.Duration : 0 }
                    : null;
                engaged = PlayOnStart;
            }
        }
        else if (changed)
        {
            if (LoadClip(id) is { } next)
            {
                Play(next);
            }
            else
            {
                Stop();
            }
        }
        else if (current is not null && current.Clip.Id == id && LoadClip(id) is { } reloaded)
        {
            current = new Layer(reloaded) { Time = AnimationSampler.WrapTime(current.Time, reloaded.Duration, Loop) };
        }
    }

    AnimationClipAsset? LoadClip(Guid id)
    {
        if (id == Guid.Empty)
        {
            return null;
        }

        var clip = Assets is { } assets ? AnimationClipAsset.Resolve(assets, id) : null;
        if (clip is null)
        {
            Report(id, "clip");
        }

        return clip;
    }

    SkeletonAsset? LoadSkeleton(Guid id)
    {
        var loaded = Assets is { } assets ? SkeletonAsset.Resolve(assets, id) : null;
        if (loaded is null)
        {
            Report(id, "skeleton");
        }

        return loaded;
    }

    void Report(Guid id, string kind)
    {
        if (reported.Add(id))
        {
            Log.Logger.LogWarning("Animator on {Node} cannot load {Kind} {AssetId}", Node?.Name, kind, id);
        }
    }

    sealed class Layer(AnimationClipAsset clip)
    {
        public AnimationClipAsset Clip { get; } = clip;
        public float Time { get; set; }
        public SkeletonAsset? Target { get; set; }
        public SkeletonAsset? SourceSkeleton { get; set; }
        public AnimationRetargeter? Map { get; set; }
        public AnimationPose? Source { get; set; }
    }
}
