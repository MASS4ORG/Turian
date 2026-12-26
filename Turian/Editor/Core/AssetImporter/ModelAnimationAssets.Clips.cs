namespace Turian.Editor.Core;

static partial class ModelAnimationAssets
{
    // Half the angle between two orientations is what their difference measures, so this is about 0.01 degree.
    const float orientationTolerance = 8.7e-5f;
    const float relativeTolerance = 1e-4f;
    const int longestSpan = 64;

    /// <summary>The keys of one animated property as read from a file, before reduction.</summary>
    /// <param name="Node">Skeleton node index.</param>
    /// <param name="Target">Animated part of the node's transform.</param>
    /// <param name="Interpolation">How values between keys are found.</param>
    /// <param name="Times">Key times in seconds.</param>
    /// <param name="Values">Key values packed as <see cref="AnimationTrack"/> defines.</param>
    public readonly record struct Channel(
        int Node, AnimationTarget Target, AnimationInterpolation Interpolation, float[] Times, float[] Values);

    /// <summary>The keys of one morph target weight as read from a file, before reduction.</summary>
    /// <param name="Node">Skeleton node index of the mesh.</param>
    /// <param name="Target">The morph target's name.</param>
    /// <param name="Interpolation">How values between keys are found.</param>
    /// <param name="Times">Key times in seconds.</param>
    /// <param name="Values">One weight a key, three when cubic.</param>
    public readonly record struct WeightChannel(
        int Node, string Target, AnimationInterpolation Interpolation, float[] Times, float[] Values);

    const float weightTolerance = 1e-4f;

    /// <summary>
    /// Builds a clip child, shifting its first key to time zero and dropping keys that interpolation reproduces and
    /// positions and scales that stay at rest.
    /// </summary>
    public static AnimationClipAsset Clip(
        Guid parentAssetId, string filePath, int index, string name, SkeletonAsset skeleton, List<Channel> channels,
        List<WeightChannel>? weights = null)
    {
        weights ??= [];
        var first = float.MaxValue;
        var last = float.MinValue;
        foreach (var keyTimes in channels.Select(static c => c.Times).Concat(weights.Select(static w => w.Times))
                     .Where(static t => t.Length > 0))
        {
            first = Math.Min(first, keyTimes[0]);
            last = Math.Max(last, keyTimes[^1]);
        }

        var tracks = new List<AnimationTrack>();
        var times = new List<float>();
        var values = new List<float>();
        var positionTolerance = relativeTolerance * Size(skeleton);
        foreach (var channel in channels.Where(static c => c.Times.Length > 0))
        {
            var rest = skeleton.Rest[channel.Node];
            var (size, tolerance, restValue) = channel.Target switch
            {
                AnimationTarget.Position => (3, positionTolerance, Floats(rest.Position)),
                AnimationTarget.Scale => (3, relativeTolerance, Floats(rest.Scale)),
                _ => (4, orientationTolerance, []),
            };
            var quaternion = channel.Target == AnimationTarget.Orientation;
            var stride = channel.Interpolation == AnimationInterpolation.CubicSpline ? size * 3 : size;
            var interpolation = channel.Interpolation;
            List<int> kept;
            var valueOffset = 0;
            if (IsConstant(channel, size, stride, tolerance, quaternion))
            {
                valueOffset = stride - size == 0 ? 0 : size;
                // An animation-only file may rest in a posed frame, so an orientation is kept: other models rest elsewhere.
                if (!quaternion && Near(channel.Values.AsSpan(valueOffset, size), restValue, tolerance, false))
                {
                    continue;
                }

                kept = [0];
                interpolation = AnimationInterpolation.Step;
                stride = size;
            }
            else
            {
                kept = interpolation == AnimationInterpolation.Linear
                    ? Reduce(channel.Times, channel.Values, size, tolerance, quaternion)
                    : [.. Enumerable.Range(0, channel.Times.Length)];
            }

            tracks.Add(new AnimationTrack(
                channel.Node, channel.Target, interpolation, kept.Count, times.Count, values.Count));
            foreach (var key in kept)
            {
                times.Add(channel.Times[key] - first);
                values.AddRange(channel.Values.AsSpan((key * stride) + valueOffset, stride));
            }
        }

        var morphTracks = new List<MorphTrack>();
        foreach (var channel in weights.Where(static c => c.Times.Length > 0))
        {
            var cubic = channel.Interpolation == AnimationInterpolation.CubicSpline;
            var stride = cubic ? 3 : 1;
            var interpolation = channel.Interpolation;
            List<int> kept;
            if (interpolation == AnimationInterpolation.Linear)
            {
                kept = Reduce(channel.Times, channel.Values, 1, weightTolerance, false);
            }
            else
            {
                kept = [.. Enumerable.Range(0, channel.Times.Length)];
            }

            morphTracks.Add(new MorphTrack(
                channel.Node, channel.Target, interpolation, kept.Count, times.Count, values.Count));
            foreach (var key in kept)
            {
                times.Add(channel.Times[key] - first);
                values.AddRange(channel.Values.AsSpan(key * stride, stride));
            }
        }

        return new AnimationClipAsset
        {
            Id = AssetIdFactory.Derive(parentAssetId, $"animation:{index}"),
            RelativePath = $"{Path.GetFileName(filePath)}#animation:{name}",
            Name = name,
            Duration = Math.Max(0f, last - first),
            Skeleton = new AssetReference<SkeletonAsset>(skeleton.Id),
            Tracks = [.. tracks],
            MorphTracks = [.. morphTracks],
            Times = [.. times],
            Values = [.. values],
        };
    }

    static float[] Floats(Vector3 value) => [value.X, value.Y, value.Z];

    // The diagonal of the box around the rest pose's joints, the yardstick for position errors.
    static float Size(SkeletonAsset skeleton)
    {
        var globals = new Matrix4x4[skeleton.Rest.Count];
        var bounds = Bounds.Empty;
        for (var i = 0; i < globals.Length; i++)
        {
            var rest = skeleton.Rest[i];
            globals[i] = Matrix4x4.CreateScale(rest.Scale) * Matrix4x4.CreateFromQuaternion(rest.Orientation)
                * Matrix4x4.CreateTranslation(rest.Position);
            if (skeleton.Parents[i] >= 0)
            {
                globals[i] *= globals[skeleton.Parents[i]];
            }

            bounds = bounds.Encapsulate(globals[i].Translation);
        }

        return bounds.IsEmpty ? 0f : bounds.Size.Length();
    }

    static bool IsConstant(Channel channel, int size, int stride, float tolerance, bool quaternion)
    {
        var cubic = stride != size;
        var first = channel.Values.AsSpan(cubic ? size : 0, size);
        for (var key = 0; key < channel.Times.Length; key++)
        {
            var at = channel.Values.AsSpan(key * stride, stride);
            if (!Near(at.Slice(cubic ? size : 0, size), first, tolerance, quaternion)
                || (cubic && (at[..size].ContainsAnyExcept(0f) || at[^size..].ContainsAnyExcept(0f))))
            {
                return false;
            }
        }

        return true;
    }

    static bool Near(ReadOnlySpan<float> a, ReadOnlySpan<float> b, float tolerance, bool quaternion)
    {
        var sign = 1f;
        if (quaternion && (a[0] * b[0]) + (a[1] * b[1]) + (a[2] * b[2]) + (a[3] * b[3]) < 0f)
        {
            sign = -1f;
        }

        var sum = 0f;
        for (var i = 0; i < a.Length; i++)
        {
            var difference = a[i] - (sign * b[i]);
            sum += difference * difference;
        }

        return sum <= tolerance * tolerance;
    }

    // Extends each span while every key inside it is reproduced; the span cap keeps this linear in the key count.
    static List<int> Reduce(float[] times, float[] values, int size, float tolerance, bool quaternion)
    {
        List<int> kept = [0];
        var start = 0;
        for (var end = 2; end < times.Length; end++)
        {
            if (end - start <= longestSpan && Reproduces(start, end))
            {
                continue;
            }

            start = end - 1;
            kept.Add(start);
        }

        if (times.Length > 1)
        {
            kept.Add(times.Length - 1);
        }

        return kept;

        bool Reproduces(int from, int to)
        {
            Span<float> between = stackalloc float[4];
            for (var key = from + 1; key < to; key++)
            {
                var amount = (times[key] - times[from]) / (times[to] - times[from]);
                var a = values.AsSpan(from * size, size);
                var b = values.AsSpan(to * size, size);
                if (quaternion)
                {
                    var q = Quaternion.Slerp(
                        new Quaternion(a[0], a[1], a[2], a[3]), new Quaternion(b[0], b[1], b[2], b[3]), amount);
                    (between[0], between[1], between[2], between[3]) = (q.X, q.Y, q.Z, q.W);
                }
                else
                {
                    for (var i = 0; i < size; i++)
                    {
                        between[i] = a[i] + ((b[i] - a[i]) * amount);
                    }
                }

                if (!Near(values.AsSpan(key * size, size), between[..size], tolerance, quaternion))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
