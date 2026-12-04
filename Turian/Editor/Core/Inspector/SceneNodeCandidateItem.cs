namespace Turian.Editor.Core;

/// <summary>DTO for scene node picker candidates in the inspector.</summary>
[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
public sealed record SceneNodeCandidateItem(Guid NodeId, string Name);
