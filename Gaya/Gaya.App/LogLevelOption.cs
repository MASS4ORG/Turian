namespace Gaya.App;

/// <summary>Reads the minimum logging level from the <c>--log-level</c> option.</summary>
static class LogLevelOption
{
    const string Name = "--log-level";

    /// <summary>Defaults to Information; accepts a named level after the option.</summary>
    /// <param name="arguments">The process arguments.</param>
    /// <param name="level">The level sent to the console.</param>
    /// <param name="error">Why the option is unusable, or null when it is fine.</param>
    /// <returns>False when the option has no value or an unknown one.</returns>
    internal static bool TryRead(IReadOnlyList<string> arguments, out LogLevel level, out string? error)
    {
        level = LogLevel.Information;
        error = null;
        for (var index = 0; index < arguments.Count; index++)
        {
            if (arguments[index] != Name)
            {
                continue;
            }

            if (++index == arguments.Count)
            {
                error = $"{Name} requires a logging level.";
                return false;
            }

            if (!Enum.GetNames<LogLevel>().Contains(arguments[index], StringComparer.OrdinalIgnoreCase))
            {
                error = $"Unknown logging level '{arguments[index]}'.";
                return false;
            }

            level = Enum.Parse<LogLevel>(arguments[index], ignoreCase: true);
            return true;
        }

        return true;
    }
}
