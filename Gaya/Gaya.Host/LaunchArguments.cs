namespace Gaya.Host;

/// <summary>Reads what the process was asked to open from its command line.</summary>
public static class LaunchArguments
{
    /// <summary>The option that names the target and is equivalent to a leading positional argument.</summary>
    public const string ProjectOption = "--project";

    /// <summary>Separates a leading positional launch target from the options that follow it.</summary>
    /// <param name="args">The process arguments.</param>
    /// <param name="target">The leading argument when it is not an option, otherwise null.</param>
    /// <returns>The arguments without the leading target, so options are read at the same positions either way.</returns>
    public static string[] Split(IReadOnlyList<string> args, out string? target)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count > 0 && args[0].Length > 0 && args[0][0] != '-')
        {
            target = args[0];
            return [.. args.Skip(1)];
        }

        target = null;
        return [.. args];
    }

    /// <summary>The path to open at startup: the leading positional argument, else the value of <c>--project</c>.</summary>
    /// <param name="args">The process arguments.</param>
    /// <returns>The target as written, or null when the command line names none.</returns>
    public static string? Target(IReadOnlyList<string> args)
    {
        var rest = Split(args, out var target);
        if (target is not null)
        {
            return target;
        }

        var index = Array.IndexOf(rest, ProjectOption);
        return index >= 0 && index < rest.Length - 1 ? rest[index + 1] : null;
    }
}
