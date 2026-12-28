namespace Turian;

/// <summary>
/// Places a component type at a custom path in editor Add Component menus.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AddComponentMenuAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AddComponentMenuAttribute"/> class.
    /// </summary>
    /// <param name="menuName">The slash-separated menu path shown by the editor.</param>
    public AddComponentMenuAttribute(string? menuName = null)
    {
        MenuName = menuName;
    }

    /// <summary>
    /// Gets the slash-separated menu path shown by the editor.
    /// </summary>
    public string? MenuName { get; }
}
