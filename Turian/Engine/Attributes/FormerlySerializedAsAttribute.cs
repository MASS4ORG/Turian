namespace Turian;

/// <summary>Loads a member from data saved under an earlier name; repeat it for each earlier name.</summary>
/// <param name="oldName">The name the member was saved under.</param>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true)]
public sealed class FormerlySerializedAsAttribute(string oldName) : Attribute
{
    /// <summary>The name the member was saved under.</summary>
    public string OldName { get; } = oldName;
}
