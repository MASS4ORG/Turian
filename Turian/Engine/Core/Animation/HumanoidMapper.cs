namespace Turian.Engine.Core;

/// <summary>Recognises the body parts of a rig from its node names, for the common naming conventions.</summary>
// shortcut: Rigify's DEF-spine chain names hips and head like spine bones and is not detected; add when such a file
// shows up.
[PublicAPI]
public static class HumanoidMapper
{
    static readonly HumanoidBone[] required =
    [
        HumanoidBone.Hips, HumanoidBone.Spine, HumanoidBone.Head,
        HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand,
        HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightHand,
        HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot,
        HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot,
    ];

    static readonly string[] prefixes = ["mixamorig", "def", "bip", "j", "c", "f"];

    /// <summary>Finds the node that plays each <see cref="HumanoidBone"/>.</summary>
    /// <param name="names">The node names.</param>
    /// <param name="parents">Each node's parent index, or -1; a parent precedes its children.</param>
    /// <returns>
    /// The list for <see cref="SkeletonAsset.Humanoid"/>, or an empty one when the rig is not a whole humanoid.
    /// </returns>
    public static List<int> Detect(IReadOnlyList<string> names, IReadOnlyList<int> parents)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(parents);
        var keys = new (string Name, int Side)[names.Count];
        for (var i = 0; i < keys.Length; i++)
        {
            keys[i] = Normalize(names[i]);
        }

        var bones = new int[Enum.GetValues<HumanoidBone>().Length];
        Array.Fill(bones, -1);

        int Find(int side, int under, params ReadOnlySpan<string> aliases)
        {
            foreach (var alias in aliases)
            {
                for (var i = 0; i < keys.Length; i++)
                {
                    if (keys[i].Side == side && keys[i].Name == alias && (under < 0 || Descends(parents, i, under)))
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        void Assign(HumanoidBone bone, int side, HumanoidBone parent, params ReadOnlySpan<string> aliases)
        {
            var under = bones[(int)parent];
            if (under >= 0)
            {
                bones[(int)bone] = Find(side, under, aliases);
            }
        }

        var hips = bones[(int)HumanoidBone.Hips] = Find(0, -1, "hips", "pelvis", "hip");
        var head = hips < 0 ? -1 : Find(0, hips, "head");
        if (head < 0)
        {
            return [];
        }

        bones[(int)HumanoidBone.Head] = head;
        var spine = new List<int>();
        for (var node = parents[head]; node >= 0 && node != hips; node = parents[node])
        {
            if (keys[node] is ("neck" or "neck1", 0))
            {
                bones[(int)HumanoidBone.Neck] = node;
            }
            else if (keys[node].Side == 0 && IsSpine(keys[node].Name))
            {
                spine.Insert(0, node);
            }
        }

        if (spine.Count == 0)
        {
            return [];
        }

        bones[(int)HumanoidBone.Spine] = spine[0];
        var chest = HumanoidBone.Spine;
        if (spine.Count > 1)
        {
            chest = HumanoidBone.Chest;
            bones[(int)chest] = spine[spine.Count / 2];
        }

        if (spine.Count > 2)
        {
            chest = HumanoidBone.UpperChest;
            bones[(int)chest] = spine[^1];
        }

        for (var side = -1; side <= 1; side += 2)
        {
            var left = side < 0;
            HumanoidBone Sided(HumanoidBone leftBone, HumanoidBone rightBone) => left ? leftBone : rightBone;

            var upperLeg = Sided(HumanoidBone.LeftUpperLeg, HumanoidBone.RightUpperLeg);
            var lowerLeg = Sided(HumanoidBone.LeftLowerLeg, HumanoidBone.RightLowerLeg);
            var foot = Sided(HumanoidBone.LeftFoot, HumanoidBone.RightFoot);
            Assign(upperLeg, side, HumanoidBone.Hips, "upperleg", "upleg", "thigh");
            Assign(lowerLeg, side, upperLeg, "lowerleg", "leg", "calf", "shin");
            Assign(foot, side, lowerLeg, "foot");
            Assign(Sided(HumanoidBone.LeftToes, HumanoidBone.RightToes), side, foot, "toes", "toebase", "toe", "ball");

            var shoulder = Sided(HumanoidBone.LeftShoulder, HumanoidBone.RightShoulder);
            var upperArm = Sided(HumanoidBone.LeftUpperArm, HumanoidBone.RightUpperArm);
            var lowerArm = Sided(HumanoidBone.LeftLowerArm, HumanoidBone.RightLowerArm);
            var hand = Sided(HumanoidBone.LeftHand, HumanoidBone.RightHand);
            Assign(shoulder, side, chest, "shoulder", "clavicle");
            Assign(upperArm, side, bones[(int)shoulder] < 0 ? chest : shoulder, "upperarm", "arm");
            Assign(lowerArm, side, upperArm, "lowerarm", "forearm");
            Assign(hand, side, lowerArm, "hand", "wrist", "palm", "fist");

            var thumb = (int)Sided(HumanoidBone.LeftThumb1, HumanoidBone.RightThumb1);
            var metacarpal = Find(side, -1, "thumbmetacarpal") >= 0;
            for (var finger = 0; finger < 5; finger++)
            {
                var name = finger switch { 0 => "thumb", 1 => "index", 2 => "middle", 3 => "ring", _ => "little" };
                var other = finger == 4 ? "pinky" : name;
                var parent = hand;
                for (var joint = 0; joint < 3; joint++)
                {
                    var bone = (HumanoidBone)(thumb + (finger * 3) + joint);
                    var segment = (finger, joint, metacarpal) switch
                    {
                        (0, 0, true) => "metacarpal",
                        (0, 1, true) => "proximal",
                        (_, 0, _) => "proximal",
                        (_, 1, _) => "intermediate",
                        _ => "distal",
                    };
                    var number = (joint + 1).ToString(CultureInfo.InvariantCulture);
                    Assign(bone, side, parent, "hand" + name + number, "hand" + other + number, name + number,
                        other + number, name + segment, other + segment);
                    parent = bone;
                }
            }
        }

        foreach (var bone in required)
        {
            if (bones[(int)bone] < 0)
            {
                return [];
            }
        }

        return [.. bones];
    }

    static bool Descends(IReadOnlyList<int> parents, int node, int ancestor)
    {
        for (node = parents[node]; node >= 0; node = parents[node])
        {
            if (node == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    static bool IsSpine(string name)
    {
        var stem = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        return stem is "spine" or "chest" or "upperchest" or "abdomen" or "torso" or "waist";
    }

    // Splits at separators, capitals and digits, pulls out the side marker and rig prefixes, and joins the rest.
    static (string Name, int Side) Normalize(string name)
    {
        var text = name.AsSpan(name.LastIndexOf(':') + 1);
        var result = new StringBuilder();
        var token = new StringBuilder();
        var side = 0;

        void Flush()
        {
            var word = token.ToString();
            token.Clear();
            if (word is "l" or "left")
            {
                side = -1;
            }
            else if (word is "r" or "right")
            {
                side = 1;
            }
            else if (word.Length > 0 && !(result.Length == 0 && IsPrefix(word)))
            {
                result.Append(char.IsAsciiDigit(word[0]) ? word.TrimStart('0') : word);
            }
        }

        var skipNumber = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!char.IsLetterOrDigit(c))
            {
                Flush();
                continue;
            }

            if (i > 0 && ((char.IsUpper(c) && (char.IsLower(text[i - 1])
                        || (i + 1 < text.Length && char.IsLower(text[i + 1]))))
                    || char.IsDigit(c) != char.IsDigit(text[i - 1])))
            {
                Flush();
            }

            // The number in "Bip01" belongs to the prefix.
            skipNumber = char.IsDigit(c) && result.Length == 0
                && (skipNumber || (i >= 3 && text[..i].EndsWith("bip", StringComparison.OrdinalIgnoreCase)));
            if (!skipNumber)
            {
                token.Append(char.ToLowerInvariant(c));
            }
        }

        Flush();
        return (result.ToString(), side);
    }

    static bool IsPrefix(string word) => Array.IndexOf(prefixes, word) >= 0;
}
