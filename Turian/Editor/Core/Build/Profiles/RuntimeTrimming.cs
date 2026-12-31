namespace Turian.Editor.Core;

/// <summary>
/// Leaves the parts of the .NET libraries a game never uses out of its export. The engine, bricks and scripts stay
/// whole, because scenes and settings reach their members by reflection.
/// </summary>
public static class RuntimeTrimming
{
    /// <summary>Adds the trimming properties and items to a generated game project, unless the profile opts out.</summary>
    /// <param name="project">The generated project, not yet saved.</param>
    /// <param name="profile">The profile being exported; null trims, as a new profile does.</param>
    public static void AddTo(ProjectRootElement project, BuildProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(project);
        var group = project.AddPropertyGroup();
        if (profile?.OptimizeSize == false)
        {
            group.AddProperty("PublishTrimmed", "false");
            group.AddProperty("PublishReadyToRun", "false");
            return;
        }

        group.AddProperty("PublishTrimmed", "true");
        group.AddProperty("TrimMode", "partial");
        // The SDK turns reflection-based JSON off in trimmed apps; scenes and settings are read with it.
        group.AddProperty("JsonSerializerIsReflectionEnabledByDefault", "true");
        // The warnings are about the reflection of assemblies that stay whole.
        group.AddProperty("SuppressTrimAnalysisWarnings", "true");

        var items = project.AddItemGroup();
        // Bindings of a whole native API: a game calls few of their members, and always directly.
        items.AddItem("TrimmableAssembly",
            "Silk.NET.Vulkan;Silk.NET.Vulkan.Extensions.EXT;Silk.NET.Vulkan.Extensions.KHR");
        // A script can declare a collection that only the scene reader creates, which the trimmer cannot see.
        items.AddItem("TrimmerRootAssembly", "System.Collections;System.Collections.Immutable;System.ObjectModel");

        // The trimmer copies the read-only files of a store-installed brick as they are, and later steps rewrite them.
        var target = project.AddTarget("MakeTrimmedAssembliesWritable");
        target.AfterTargets = "ILLink";
        target.Condition = "'$(PublishTrimmed)' == 'true'";
        AddCommand(target, "chmod -R u+w \"$(IntermediateOutputPath)linked\"", "'$(OS)' != 'Windows_NT'");
        AddCommand(target, "attrib -R \"$(IntermediateOutputPath)linked\\*\"", "'$(OS)' == 'Windows_NT'");
    }

    static void AddCommand(ProjectTargetElement target, string command, string condition)
    {
        var task = target.AddTask("Exec");
        task.SetParameter("Command", command);
        task.Condition = condition;
    }
}
