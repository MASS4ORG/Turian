namespace Gaya.TextEditor.Lsp;

/// <summary>The waits and limits of a <see cref="LanguageClient"/>; every default suits a real server, and a test
/// shortens them.</summary>
public sealed record LanguageClientOptions
{
    /// <summary>How long the server may take to answer <c>initialize</c>.</summary>
    public TimeSpan InitializeTimeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>How long the server may take to answer <c>shutdown</c> before it is killed.</summary>
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long the server may take to end after <c>exit</c> before it is killed.</summary>
    public TimeSpan ExitTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The wait before the first restart after a crash; each further crash doubles it.</summary>
    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between restarts.</summary>
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How many crashes within <see cref="CrashWindow"/> make the client give up.</summary>
    public int MaxCrashes { get; init; } = 5;

    /// <summary>The span in which <see cref="MaxCrashes"/> crashes make the client give up.</summary>
    public TimeSpan CrashWindow { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>The clock the crash window is measured on.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>Where a <see cref="LanguageClient"/> is in its life.</summary>
public enum LanguageClientState
{
    /// <summary>Not started yet.</summary>
    Created,

    /// <summary>Resolving, launching or initializing the server.</summary>
    Starting,

    /// <summary>The server is initialized and serving documents.</summary>
    Running,

    /// <summary>The server crashed and a new one starts after a wait.</summary>
    Restarting,

    /// <summary>The definition has no server to launch; nothing is retried.</summary>
    Unavailable,

    /// <summary>The server crashed too often and the client gave up.</summary>
    Failed,

    /// <summary>The client was shut down.</summary>
    Stopped,
}

/// <summary>One step of a piece of work the server reports (<c>$/progress</c>), with the title its beginning
/// gave.</summary>
/// <param name="Token">The progress token, as the server wrote it.</param>
/// <param name="Kind">Either <c>begin</c>, <c>report</c> or <c>end</c>.</param>
/// <param name="Title">The title of the work, from its beginning.</param>
/// <param name="Message">What is being done now.</param>
/// <param name="Percentage">How far along the work is, from 0 to 100.</param>
public sealed record ServerProgress(string Token, string Kind, string? Title, string? Message, int? Percentage);
