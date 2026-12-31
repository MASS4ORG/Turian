namespace Turian.Editor.Core;

/// <summary>What a built game runs as.</summary>
public enum BuildTarget
{
    /// <summary>A player with a window, renderer and input: the game people play.</summary>
    Client,

    /// <summary>
    /// A dedicated server: client-only bricks and the bricks depending on them are left out, scripts compile with
    /// <c>TURIAN_SERVER</c>, and the game runs the engine's headless player.
    /// </summary>
    Server,
}

/// <summary>
/// One way the project builds a game, the Unity build profile counterpart: the target, platform, configuration and
/// script symbols, and in <see cref="ProjectSettingsCollection.Settings"/> the settings that replace the project's
/// of the same kind, usually variants of them. A project keeps several, registered in its <see cref="ProjectAsset"/>,
/// such as a client and a server built from the same scenes and scripts.
/// </summary>
[CreateAssetMenu(fileName: "NewBuildProfile", path: "Build/Build Profile")]
[TypeId(TypeIdValue)]
public class BuildProfile : ProjectSettingsCollection
{
    /// <summary>The <see cref="TypeIdAttribute"/> value, read by build tools without loading the asset.</summary>
    public const string TypeIdValue = "871cd819-cb92-4f78-a849-4a66309b3de6";

    /// <summary>The symbol server builds define for their scripts, as Unity's <c>UNITY_SERVER</c>.</summary>
    public const string ServerSymbol = "TURIAN_SERVER";

    /// <summary>The symbol development builds define for their scripts, as Unity's <c>DEVELOPMENT_BUILD</c>.</summary>
    public const string DevelopmentSymbol = "DEVELOPMENT_BUILD";

    /// <summary>The profile name; empty uses the file name. Exports go to <c>Output/&lt;name&gt;</c>.</summary>
    public string? Name { get; set; }

    /// <summary>The id of the <see cref="IBuildPlatform"/> the game exports to; <c>desktop</c> by default.</summary>
    [OnValueChanged(nameof(AdoptPlatform))]
    public string Platform { get; set; } = BuildPlatforms.Desktop;

    /// <summary>What the game runs as.</summary>
    public BuildTarget Target { get; set; } = BuildTarget.Client;

    /// <summary>
    /// The .NET runtime identifier to publish for, such as <c>linux-x64</c>; empty uses this machine's.
    /// </summary>
    public string? RuntimeIdentifier { get; set; }

    /// <summary>Release ships optimized code without debug symbols; Debug keeps them and shows diagnostics.</summary>
    public BuildConfiguration Configuration { get; set; } = BuildConfiguration.Release;

    /// <summary>
    /// A development build, as Unity's: it shows diagnostics such as the frame rate in the window title and defines
    /// <c>DEVELOPMENT_BUILD</c>, whatever the configuration.
    /// </summary>
    public bool Development { get; set; }

    /// <summary>
    /// Leaves unused .NET library code out of the export and compiles the rest ahead of time: a much smaller game that
    /// starts faster, for a slower export. Turn it off while exporting often. NativeAOT exports always do both.
    /// </summary>
    public bool OptimizeSize { get; set; } = true;

    /// <summary>Optional package selection, budgets and validation policy for this profile.</summary>
    public BuildDelivery? Delivery { get; set; }

    // A platform picked in a form keeps the target and runtime only when it supports them.
    void AdoptPlatform()
    {
        var platform = BuildPlatforms.Find(Platform);
        if (!platform.Targets.Contains(Target))
        {
            Target = platform.Targets[0];
        }

        if (!platform.RuntimeIdentifiers.Contains(RuntimeIdentifier ?? string.Empty))
        {
            RuntimeIdentifier = platform.Id == BuildPlatforms.Desktop ? null : platform.RuntimeIdentifiers.FirstOrDefault();
        }
    }

    /// <summary>Copies this profile for a local development build without changing its authored settings.</summary>
    /// <returns>A temporary profile retaining the platform, configuration and settings overrides.</returns>
    internal BuildProfile ForDevelopment()
    {
        var copy = (BuildProfile)MemberwiseClone();
        copy.Development = true;
        copy.Settings = [.. Settings];
        return copy;
    }

    /// <summary>Uses generated startup composition and NativeAOT for a desktop server export.</summary>
    public bool NativeAot { get; set; }

    /// <summary>Extra conditional compilation symbols for the game's scripts, separated by semicolons.</summary>
    public string? ScriptingDefines { get; set; }

    /// <summary>
    /// The symbols the game and its scripts compile with: the target's and development's own, then
    /// <see cref="ScriptingDefines"/>.
    /// </summary>
    public IReadOnlyList<string> Symbols =>
    [
        .. Target == BuildTarget.Server ? [ServerSymbol] : Array.Empty<string>(),
        .. Development ? [DevelopmentSymbol] : Array.Empty<string>(),
        .. (ScriptingDefines ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
    ];
}
