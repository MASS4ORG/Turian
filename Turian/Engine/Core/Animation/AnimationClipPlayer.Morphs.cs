namespace Turian.Engine.Core;

public sealed partial class AnimationClipPlayer
{
    // The pose channels each morph track writes, for the channel list they were resolved against.
    IReadOnlyList<MorphChannel>? morphChannels;
    int[][] morphMap = [];

    void SampleMorphs(float at, AnimationPose pose)
    {
        if (Clip.MorphTracks.Length == 0 || pose.MorphChannels.Count == 0)
        {
            return;
        }

        if (!ReferenceEquals(morphChannels, pose.MorphChannels))
        {
            morphChannels = pose.MorphChannels;
            morphMap = [.. Clip.MorphTracks.Select(ResolveChannels)];
        }

        for (var t = 0; t < morphMap.Length; t++)
        {
            if (morphMap[t].Length == 0)
            {
                continue;
            }

            var weight = AnimationSampler.SampleMorph(Clip, in Clip.MorphTracks[t], at);
            foreach (var channel in morphMap[t])
            {
                pose.MorphWeights[channel] = weight;
                pose.MorphDriven[channel] = true;
            }
        }
    }

    // Targets match by name. The mesh node of the track's own name wins; without one, every mesh with the target.
    int[] ResolveChannels(MorphTrack track)
    {
        var node = sourceSkeleton is { } source && track.Node < source.Names.Count ? source.Names[track.Node] : null;
        var same = ReferenceEquals(sourceSkeleton, target);
        List<int> named = [];
        List<int> onNode = [];
        for (var i = 0; i < morphChannels!.Count; i++)
        {
            var channel = morphChannels[i];
            if (!string.Equals(channel.Name, track.Target, StringComparison.Ordinal))
            {
                continue;
            }

            named.Add(i);
            if (same ? channel.Node == track.Node : string.Equals(target!.Names[channel.Node], node,
                    StringComparison.Ordinal))
            {
                onNode.Add(i);
            }
        }

        return [.. onNode.Count > 0 || same ? onNode : named];
    }
}
