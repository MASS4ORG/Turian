namespace Gaya.Plugin.Turian;

/// <summary>
/// Translates Guinevere input into the Silk.NET key and button enums the engine exposes to gameplay
/// code, so a script reads the same <see cref="Silk.NET.Input.Key"/> values whether it runs in the
/// Studio's play mode or in the standalone runtime. The Guinevere counterpart of StudioA's
/// <c>AvaloniaInputMap</c>.
/// </summary>
static class GuinevereInputMap
{
    /// <summary>The GLFW codes shared by Guinevere and Silk.NET, paired once for input polling.</summary>
    public static IReadOnlyList<(KeyboardKey Source, SilkKey Target)> Keys { get; } =
        [.. Enum.GetValues<KeyboardKey>().Where(static key => key != KeyboardKey.Unknown).Distinct()
            .Select(static key => (key, (SilkKey)(int)key)).Where(static pair => Enum.IsDefined(pair.Item2))];

    /// <summary>Every mouse button the Game panel watches.</summary>
    public static IReadOnlyList<MouseButton> Buttons { get; } = [.. Enum.GetValues<MouseButton>()];

    /// <summary>Maps a Guinevere mouse button, which shares the same ordering.</summary>
    /// <param name="button">The Guinevere button.</param>
    /// <returns>The engine's button, or null.</returns>
    public static SilkMouseButton? ToSilkMouseButton(MouseButton button) =>
        Enum.IsDefined((SilkMouseButton)(int)button) ? (SilkMouseButton)(int)button : null;
}
