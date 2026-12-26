namespace Turian.Engine.Core;

// One property being animated: this frame's weighted contributions, and the value to give back.
abstract class PropertyChannel(PropertyMember member, Component target)
{
    Vector4 sum;
    Vector4 original;
    Vector4 shown;
    Vector4 frozen;
    float total;
    float best;
    bool driven;
    bool hasFrozen;

    internal PropertyMember Member => member;

    internal Component Target => target;

    protected abstract Vector4 Capture();

    protected abstract void Write(Vector4 value);

    internal abstract void Restore();

    internal void Add(Vector4 value, float weight)
    {
        if (!(weight > 0))
        {
            return;
        }

        if (!driven && !(total > 0))
        {
            original = Capture();
        }

        total += weight;
        if (member.IsStep)
        {
            // The first of equal weights stays, and the incoming clip is added first.
            if (weight > best)
            {
                best = weight;
                sum = value;
            }
        }
        else if (member.IsRotation)
        {
            sum = total - weight > 0
                ? PropertyTrack.Pack(Quaternion.Slerp(PropertyTrack.Unpack(sum), PropertyTrack.Unpack(value),
                    weight / total))
                : value;
        }
        else
        {
            sum += value * weight;
        }
    }

    internal void Apply()
    {
        if (!(total > 0))
        {
            Release();
            return;
        }

        var rest = Math.Max(1 - total, 0);
        if (member.IsStep && rest > best)
        {
            shown = original;
            Restore();
        }
        else
        {
            shown = member.IsStep ? sum
                : member.IsRotation
                    ? PropertyTrack.Pack(Quaternion.Slerp(PropertyTrack.Unpack(original), PropertyTrack.Unpack(sum),
                        1 - rest))
                    : (sum / Math.Max(total, 1)) + (original * rest);
            Write(shown);
        }

        driven = true;
        sum = default;
        total = best = 0;
    }

    internal void Release()
    {
        if (driven && !target.IsDestroyed)
        {
            Restore();
        }

        driven = hasFrozen = false;
        sum = default;
        total = best = 0;
    }

    internal void Freeze()
    {
        frozen = shown;
        hasFrozen = driven;
    }

    internal void AddFrozen(float weight)
    {
        if (hasFrozen)
        {
            Add(frozen, weight);
        }
    }
}

// Binds tracks to the components under one animator and mixes what its players say about each property.
sealed class PropertyAnimationMixer
{
    readonly Dictionary<PropertyTrack, Binding> bindings = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<(Component, PropertyMember), PropertyChannel> channels = [];
    readonly List<PropertyChannel> all = [];
    readonly HashSet<(Guid, Guid, string)> reported = [];

    internal void Add(AnimatorComponent animator, PropertyAnimationAsset asset, float time, float weight)
    {
        var tracks = asset.Tracks;
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            if (track.Keys.Count == 0)
            {
                continue;
            }

            if (!bindings.TryGetValue(track, out var binding) || !binding.Matches(track))
            {
                bindings[track] = binding = new Binding(track, Bind(animator, asset, track));
            }

            if (binding.Channel is { } channel && !channel.Target.IsDestroyed)
            {
                channel.Add(track.Evaluate(time, channel.Member.IsStep, channel.Member.IsRotation), weight);
            }
        }
    }

    internal void Apply()
    {
        for (var i = 0; i < all.Count; i++)
        {
            if (!all[i].Target.IsDestroyed)
            {
                all[i].Apply();
            }
        }
    }

    internal void Freeze()
    {
        for (var i = 0; i < all.Count; i++)
        {
            all[i].Freeze();
        }
    }

    internal void AddFrozen(float weight)
    {
        for (var i = 0; i < all.Count; i++)
        {
            all[i].AddFrozen(weight);
        }
    }

    // Gives every property its own value back and forgets the bindings.
    internal void Release()
    {
        for (var i = 0; i < all.Count; i++)
        {
            all[i].Release();
        }

        all.Clear();
        channels.Clear();
        bindings.Clear();
    }

    // shortcut: a target that is missing is not looked for again until the track changes or playback stops.
    PropertyChannel? Bind(AnimatorComponent animator, PropertyAnimationAsset asset, PropertyTrack track)
    {
        if (!TypeRegistry.TryGetType(track.ComponentType, out var type) || type is null)
        {
            Report(animator, asset, track, track.ComponentType.ToString(), "is not a known component type");
            return null;
        }

        var node = animator.TargetNode(track);
        var component = node?.Components.FirstOrDefault(type.IsInstanceOfType);
        if (component is null)
        {
            Report(animator, asset, track, type.Name, node is null ? "has no target node" : "is not on the target node");
            return null;
        }

        if (PropertyMembers.Find(component.GetType(), track.Member) is not { } member)
        {
            Report(animator, asset, track, type.Name, "has no such animatable member");
            return null;
        }

        if (!channels.TryGetValue((component, member), out var channel))
        {
            channels[(component, member)] = channel = member.CreateChannel(component);
            all.Add(channel);
        }

        return channel;
    }

    void Report(AnimatorComponent animator, PropertyAnimationAsset asset, PropertyTrack track, string component,
        string problem)
    {
        if (reported.Add((asset.Id, track.ComponentType, track.Member)))
        {
            Log.Logger.LogError("Property animation {Asset}: {Component}.{Member} on {Node} {Problem}",
                animator.NameOf(asset), component, track.Member, animator.Node?.Name, problem);
        }
    }

    sealed class Binding(PropertyTrack track, PropertyChannel? channel)
    {
        readonly Guid type = track.ComponentType;
        readonly string member = track.Member;
        readonly Guid slot = track.Slot?.AssetId ?? Guid.Empty;
        readonly HumanoidBone? bone = track.Bone;

        internal PropertyChannel? Channel => channel;

        internal bool Matches(PropertyTrack current) =>
            current.ComponentType == type && string.Equals(current.Member, member, StringComparison.Ordinal)
            && (current.Slot?.AssetId ?? Guid.Empty) == slot && current.Bone == bone;
    }
}
