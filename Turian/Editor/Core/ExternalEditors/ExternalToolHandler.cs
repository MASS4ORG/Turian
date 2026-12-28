namespace Turian.Editor.Core;

/// <summary>Handles opening files of a specific extension in an external program.</summary>
public interface IExternalToolHandler
{
    /// <summary>Normalized file extension with a leading dot (for example <c>.png</c>).</summary>
    string Extension { get; }

    /// <summary>Opens the target file described by <paramref name="context"/>.</summary>
    Task<bool> OpenAsync(EditorContext context, CancellationToken cancellationToken = default);
}

/// <summary>Persisted mapping from a file extension to an external executable and argument template.</summary>
/// <param name="Extension">File extension (with or without a leading dot), matched case-insensitively.</param>
/// <param name="ToolPath">Full path to the external tool executable.</param>
/// <param name="Arguments">Command-line argument template expanded via <see cref="EditorArgumentTemplate"/>.</param>
public sealed record ExternalToolRule(
    string Extension,
    string ToolPath,
    string Arguments = CustomEditor.DefaultTemplate)
{
    /// <summary>Normalizes <paramref name="extension"/> to lowercase with a leading dot.</summary>
    public static string NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return string.Empty;
        }

        var trimmed = extension.Trim();
        return (trimmed.StartsWith('.') ? trimmed : "." + trimmed).ToLowerInvariant();
    }
}

/// <summary>Immutable collection of per-extension external tool overrides stored in settings.</summary>
public sealed record ExternalToolMappings : IEquatable<ExternalToolMappings>
{
    /// <summary>Creates an empty rule set.</summary>
    public ExternalToolMappings() : this([]) { }

    /// <summary>Creates a rule set containing <paramref name="rules"/>.</summary>
    public ExternalToolMappings(IReadOnlyList<ExternalToolRule> rules) => Rules = rules ?? [];

    /// <summary>Configured extension-to-tool rules.</summary>
    public IReadOnlyList<ExternalToolRule> Rules { get; init; }

    /// <summary>Empty mappings.</summary>
    public static ExternalToolMappings Empty { get; } = new([]);

    /// <inheritdoc />
    public bool Equals(ExternalToolMappings? other) =>
        other is not null && Rules.Count == other.Rules.Count && Rules.SequenceEqual(other.Rules);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Rules.Count);
        foreach (var rule in Rules)
        {
            hash.Add(rule);
        }

        return hash.ToHashCode();
    }
}

/// <summary>Launches a configured executable with <see cref="EditorArgumentTemplate"/> expansion.</summary>
public sealed class CommandExternalToolHandler : IExternalToolHandler
{
    readonly string toolPath;
    readonly string arguments;
    readonly Func<EditorCommand, string, CancellationToken, Task> starter;
    readonly EditorNotifications? notifications;
    readonly ILogger? log;

    /// <summary>Creates a command-line handler for <paramref name="rule"/>.</summary>
    public CommandExternalToolHandler(
        ExternalToolRule rule,
        Func<EditorCommand, string, CancellationToken, Task>? starter = null,
        EditorNotifications? notifications = null,
        ILogger? log = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        Extension = ExternalToolRule.NormalizeExtension(rule.Extension);
        toolPath = rule.ToolPath;
        arguments = string.IsNullOrWhiteSpace(rule.Arguments) ? CustomEditor.DefaultTemplate : rule.Arguments;
        this.starter = starter ?? (static (cmd, name, ct) => EditorProcess.StartAsync(cmd, name, ct));
        this.notifications = notifications;
        this.log = log;
    }

    /// <inheritdoc />
    public string Extension { get; }

    /// <inheritdoc />
    public async Task<bool> OpenAsync(EditorContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(toolPath) || !File.Exists(toolPath))
        {
            var message = $"The external tool for '{Extension}' was not found at '{toolPath}'.";
            notifications?.Post(new EditorNotification(message, IsError: true, SettingsPath: ExternalEditorLauncher.SettingsPath));
            log?.LogWarning("External tool missing for {Extension}: {ToolPath}", Extension, toolPath);
            return false;
        }

        var expanded = EditorArgumentTemplate.Expand(arguments, context, solutionAware: false);
        var command = new EditorCommand(toolPath, expanded.Count > 0 ? expanded : [context.Target(solutionAware: false)]);
        var name = Path.GetFileNameWithoutExtension(toolPath);
        try
        {
            await starter(command, name, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            notifications?.Post(new EditorNotification(ex.Message, IsError: true, SettingsPath: ExternalEditorLauncher.SettingsPath));
            log?.LogWarning(ex, "External tool {Tool} failed for {File}", toolPath, context.File);
            return false;
        }
    }
}

/// <summary>
/// Registry mapping asset file extensions to external tools, combining programmatic
/// <see cref="IExternalToolHandler"/> registrations with user-configured <see cref="ExternalToolRule"/> overrides.
/// </summary>
[InternalService(InternalServiceLifetime.Singleton)]
public sealed class ExternalToolHandlerRegistry(
    EditorNotifications? notifications = null,
    ILogger? log = null)
{
    readonly Lock gate = new();
    readonly Dictionary<string, IExternalToolHandler> registered = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, IExternalToolHandler> configured = new(StringComparer.OrdinalIgnoreCase);

    // Replaceable in tests so launching never starts a desktop process.
    internal Func<EditorCommand, string, CancellationToken, Task>? StartCommand { get; set; }

    /// <summary>Registers a handler for its extension; an existing handler for the same extension is replaced.</summary>
    public void Register(IExternalToolHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var ext = ExternalToolRule.NormalizeExtension(handler.Extension);
        if (string.IsNullOrEmpty(ext))
        {
            throw new ArgumentException("Handler extension cannot be empty.", nameof(handler));
        }

        lock (gate)
        {
            registered[ext] = handler;
        }
    }

    /// <summary>Registers a command-based handler for <paramref name="rule"/>.</summary>
    public void Register(ExternalToolRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        Register(new CommandExternalToolHandler(rule, StartCommand, notifications, log));
    }

    /// <summary>Removes a programmatically registered handler for <paramref name="extension"/>.</summary>
    public bool Unregister(string extension)
    {
        var ext = ExternalToolRule.NormalizeExtension(extension);
        lock (gate)
        {
            return registered.Remove(ext);
        }
    }

    /// <summary>Replaces the active settings-configured rules with <paramref name="rules"/>.</summary>
    public void ApplyRules(IEnumerable<ExternalToolRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        lock (gate)
        {
            configured.Clear();
            foreach (var rule in rules)
            {
                var ext = ExternalToolRule.NormalizeExtension(rule.Extension);
                if (!string.IsNullOrEmpty(ext) && !string.IsNullOrWhiteSpace(rule.ToolPath))
                {
                    configured[ext] = new CommandExternalToolHandler(rule, StartCommand, notifications, log);
                }
            }
        }
    }

    /// <summary>Resolves the handler configured for <paramref name="path"/>'s extension, or <c>null</c> when none applies.</summary>
    public IExternalToolHandler? Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var ext = ExternalToolRule.NormalizeExtension(Path.GetExtension(path));
        if (string.IsNullOrEmpty(ext))
        {
            return null;
        }

        lock (gate)
        {
            // Explicit user settings override programmatic defaults.
            return configured.TryGetValue(ext, out var userRule)
                ? userRule
                : registered.GetValueOrDefault(ext);
        }
    }

    /// <summary>Opens <paramref name="absolutePath"/> with its registered external tool handler, if any.</summary>
    public Task<bool> OpenAsync(string absolutePath, string? projectDirectory = null, CancellationToken cancellationToken = default)
    {
        if (Resolve(absolutePath) is not { } handler)
        {
            return Task.FromResult(false);
        }

        var directory = projectDirectory ?? Path.GetDirectoryName(absolutePath) ?? string.Empty;
        return handler.OpenAsync(new EditorContext(directory, File: absolutePath), cancellationToken);
    }
}
