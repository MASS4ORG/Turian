namespace Gaya.Ai;

/// <summary>A child program that talks in lines of text; the seam that lets tests stand in for a real agent.</summary>
public interface IAgentLines : IAsyncDisposable
{
    /// <summary>What the program wrote to its error stream last, for error messages.</summary>
    string ErrorTail { get; }

    /// <summary>Reads the next line of output.</summary>
    /// <param name="cancellation">Cancels the wait.</param>
    /// <returns>The line, or null once the program ended.</returns>
    Task<string?> ReadLineAsync(CancellationToken cancellation = default);

    /// <summary>Writes one line to the program; calls are serialized.</summary>
    /// <param name="line">The text without a line break.</param>
    /// <param name="cancellation">Cancels the write.</param>
    /// <returns>A task that completes once the line was handed over.</returns>
    /// <exception cref="AgentException">The program no longer listens.</exception>
    Task WriteLineAsync(string line, CancellationToken cancellation = default);
}

/// <summary>What the agents take from the computer; replaced in tests.</summary>
public sealed class AgentHost
{
    /// <summary>Starts real programs found on this computer.</summary>
    public static AgentHost Default { get; } = new();

    /// <summary>Starts a program; the launch's file name is what <see cref="Find"/> returned.</summary>
    public Func<ProcessLaunch, IAgentLines> Start { get; init; } = static launch => new ProcessLines(launch);

    /// <summary>Finds a program by name; null when there is none.</summary>
    public Func<string, string?> Find { get; init; } = static name => ProgramLocator.Find(name, null);

    /// <summary>Reads an environment variable the programs get; null when it is not set.</summary>
    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>The clock.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>The studio's version, as told to the agents.</summary>
    public static string Version { get; } = typeof(AgentHost).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
