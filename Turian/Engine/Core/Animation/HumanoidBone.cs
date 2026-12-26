namespace Turian.Engine.Core;

/// <summary>The body parts a humanoid skeleton maps its nodes to. The numeric values are serialized: only append.</summary>
[PublicAPI]
public enum HumanoidBone
{
    /// <summary>The pelvis, whose translation carries the body.</summary>
    Hips,

    /// <summary>The lowest spine bone.</summary>
    Spine,

    /// <summary>The middle spine bone.</summary>
    Chest,

    /// <summary>The highest spine bone, which the neck and shoulders hang from.</summary>
    UpperChest,

    /// <summary>The neck.</summary>
    Neck,

    /// <summary>The head.</summary>
    Head,

    /// <summary>The left clavicle.</summary>
    LeftShoulder,

    /// <summary>The left upper arm.</summary>
    LeftUpperArm,

    /// <summary>The left forearm.</summary>
    LeftLowerArm,

    /// <summary>The left hand.</summary>
    LeftHand,

    /// <summary>The right clavicle.</summary>
    RightShoulder,

    /// <summary>The right upper arm.</summary>
    RightUpperArm,

    /// <summary>The right forearm.</summary>
    RightLowerArm,

    /// <summary>The right hand.</summary>
    RightHand,

    /// <summary>The left thigh.</summary>
    LeftUpperLeg,

    /// <summary>The left shin.</summary>
    LeftLowerLeg,

    /// <summary>The left foot.</summary>
    LeftFoot,

    /// <summary>The left toes.</summary>
    LeftToes,

    /// <summary>The right thigh.</summary>
    RightUpperLeg,

    /// <summary>The right shin.</summary>
    RightLowerLeg,

    /// <summary>The right foot.</summary>
    RightFoot,

    /// <summary>The right toes.</summary>
    RightToes,

    /// <summary>The first bone of the left thumb; each finger continues with its next two bones.</summary>
    LeftThumb1,

    /// <summary>The second bone of the left thumb.</summary>
    LeftThumb2,

    /// <summary>The third bone of the left thumb.</summary>
    LeftThumb3,

    /// <summary>The first bone of the left index finger.</summary>
    LeftIndex1,

    /// <summary>The second bone of the left index finger.</summary>
    LeftIndex2,

    /// <summary>The third bone of the left index finger.</summary>
    LeftIndex3,

    /// <summary>The first bone of the left middle finger.</summary>
    LeftMiddle1,

    /// <summary>The second bone of the left middle finger.</summary>
    LeftMiddle2,

    /// <summary>The third bone of the left middle finger.</summary>
    LeftMiddle3,

    /// <summary>The first bone of the left ring finger.</summary>
    LeftRing1,

    /// <summary>The second bone of the left ring finger.</summary>
    LeftRing2,

    /// <summary>The third bone of the left ring finger.</summary>
    LeftRing3,

    /// <summary>The first bone of the left little finger.</summary>
    LeftLittle1,

    /// <summary>The second bone of the left little finger.</summary>
    LeftLittle2,

    /// <summary>The third bone of the left little finger.</summary>
    LeftLittle3,

    /// <summary>The first bone of the right thumb.</summary>
    RightThumb1,

    /// <summary>The second bone of the right thumb.</summary>
    RightThumb2,

    /// <summary>The third bone of the right thumb.</summary>
    RightThumb3,

    /// <summary>The first bone of the right index finger.</summary>
    RightIndex1,

    /// <summary>The second bone of the right index finger.</summary>
    RightIndex2,

    /// <summary>The third bone of the right index finger.</summary>
    RightIndex3,

    /// <summary>The first bone of the right middle finger.</summary>
    RightMiddle1,

    /// <summary>The second bone of the right middle finger.</summary>
    RightMiddle2,

    /// <summary>The third bone of the right middle finger.</summary>
    RightMiddle3,

    /// <summary>The first bone of the right ring finger.</summary>
    RightRing1,

    /// <summary>The second bone of the right ring finger.</summary>
    RightRing2,

    /// <summary>The third bone of the right ring finger.</summary>
    RightRing3,

    /// <summary>The first bone of the right little finger.</summary>
    RightLittle1,

    /// <summary>The second bone of the right little finger.</summary>
    RightLittle2,

    /// <summary>The third bone of the right little finger.</summary>
    RightLittle3,
}
