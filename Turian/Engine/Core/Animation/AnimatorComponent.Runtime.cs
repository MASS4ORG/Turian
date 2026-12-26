namespace Turian.Engine.Core;

public partial class AnimatorComponent
{
    readonly HashSet<Guid> reported = [];
    AnimationClipPlayer? current;

    // The clip being faded out; null while fading from the snapshot held in `from`.
    AnimationClipPlayer? outgoing;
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

    /// <summary>The loader event assets are read through, or <c>null</c> outside a running game.</summary>
    [InjectService(Optional = true), JsonIgnore]
    public IAssetLoader? AssetLoader { get; private set; }

    /// <summary>Gets or sets a skeleton to use instead of resolving <see cref="Skeleton"/>. Never serialized.</summary>
    [JsonIgnore, Hide]
    public SkeletonAsset? SkeletonInstance { get; set; }

    /// <summary>Gets the clip being played, paused or held, or <c>null</c>.</summary>
    [JsonIgnore, Hide]
    public AnimationClipAsset? CurrentClip => current?.Clip;

    /// <summary>Gets the identity of the animation on show, or empty for a clip played directly or none.</summary>
    [JsonIgnore, Hide]
    public Guid CurrentKey => current?.Key ?? Guid.Empty;

    /// <summary>Gets a value indicating whether <see cref="Pause"/> or <see cref="Sample"/> holds the pose.</summary>
    protected bool IsPaused => paused;

    internal SkeletonAsset? TargetSkeleton => skeleton;

    /// <summary>Gets a value indicating whether playback is moving forward in time.</summary>
    [JsonIgnore, Hide]
    public bool IsPlaying => engaged && !paused && current is not null && (current.Loop || !current.AtEnd);

    /// <summary>Gets or sets the current clip's playback position in seconds.</summary>
    [JsonIgnore, Hide]
    public float Time
    {
        get => current?.Time ?? 0;
        set
        {
            if (current is not null)
            {
                current.Time = value;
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
        Start(CreatePlayer(clip), fadeSeconds);
    }

    void Start(AnimationClipPlayer player, float fadeSeconds)
    {
        chosen = true;
        if (fadeSeconds > 0 && engaged && current is not null)
        {
            // Interrupting a fade keeps the pose on show, so nothing jumps.
            if (fading && shown is not null && from is not null)
            {
                from.CopyFrom(shown);
                outgoing = null;
                properties.Freeze();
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

        current = player;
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
        properties.Release();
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
        BeginRootMotion();
        Sync();
        if (!engaged || pose is null || shown is null)
        {
            return;
        }

        if (skeleton is not null)
        {
            pose.Reset(skeleton);
        }

        Evaluate(paused ? 0 : deltaTime, pose);

        // A node that stopped being driven is written once more, at the rest value the reset gave it.
        for (var i = 0; i < bound.Length; i++)
        {
            if ((pose.Driven[i] || shown.Driven[i]) && bound[i] is { } node)
            {
                node.Transform = pose[i];
            }
        }

        WriteMorphWeights(pose, shown);
        shown.CopyFrom(pose);
        EndRootMotion();
        properties.Apply();
        Deliver();
    }

    /// <summary>Produces this frame's pose; override it to drive the skeleton with more than one clip.</summary>
    /// <param name="deltaTime">Seconds since the previous frame; zero while paused.</param>
    /// <param name="pose">The pose at rest, to be filled with its animated nodes marked as driven.</param>
    protected virtual void Evaluate(float deltaTime, AnimationPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (current is null)
        {
            return;
        }

        var step = current.Advance(deltaTime);
        var weight = 1f;
        if (fading)
        {
            fadeElapsed += deltaTime;
            weight = Math.Min(fadeElapsed / fadeDuration, 1);
            if (weight >= 1 || from is null)
            {
                EndFade();
                weight = 1;
            }
        }

        current.Sample(pose);
        RaiseEvents(current, step);
        AddProperties(current, weight);
        if (!fading)
        {
            AddRootMotion(current, step);
            return;
        }

        // A fade from a snapshot has no motion to mix with, so the incoming clip moves at full weight.
        AddRootMotion(current, step, outgoing is null ? 1 : weight);
        if (outgoing is not null)
        {
            var leaving = outgoing.Advance(deltaTime);
            outgoing.Sample(from!);
            AddRootMotion(outgoing, leaving, 1 - weight);
            AddProperties(outgoing, 1 - weight);
        }
        else
        {
            properties.AddFrozen(1 - weight);
        }

        pose.Blend(from!, 1 - weight);
    }

    void EndFade()
    {
        fading = false;
        outgoing = null;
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
        properties.Release();
        if (Node is null)
        {
            bound = [];
            pose = shown = from = null;
            return;
        }

        // Without a skeleton the poses are empty, so an animator can still play property tracks.
        bound = wanted is null ? [] : SkeletonBinding.Bind(Node, wanted);
        var morphs = BindMorphs();
        pose = new AnimationPose(bound.Length, morphs);
        shown = new AnimationPose(bound.Length, morphs);
        from = new AnimationPose(bound.Length, morphs);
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
                current = LoadClip(id) is { } start ? CreatePlayer(start)
                    : id == Guid.Empty && InitialKey is { } key ? CreateKeyPlayer(key.Id, key.Name)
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
        else if (current is not null && Assets is { } assets
            && AnimationClipAsset.Resolve(assets, current.Clip.Id) is { } reloaded
            && !ReferenceEquals(reloaded, current.Clip))
        {
            current = new AnimationClipPlayer(this, reloaded, current.Entry, current.Key) { Time = current.Time };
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

    internal SkeletonAsset? LoadSkeleton(Guid id)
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
}
