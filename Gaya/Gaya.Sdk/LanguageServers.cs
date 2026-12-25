using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gaya.Sdk;

/// <summary>A process a host starts and talks to over its standard streams.</summary>
/// <param name="FileName">The executable to start.</param>
/// <param name="Arguments">The command-line arguments, one entry each.</param>
/// <param name="WorkingDirectory">The folder to start in, or null for the host's.</param>
/// <param name="Environment">Variables added to the process's environment, or null for none.</param>
public sealed record ProcessLaunch(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    IReadOnlyDictionary<string, string>? Environment);

/// <summary>What a language server definition may use to decide how to start and configure its server.</summary>
/// <param name="Workspace">The open folder.</param>
/// <param name="Logger">Where the definition reports why a server is unavailable.</param>
public sealed record LanguageServerContext(IWorkspaceContext Workspace, ILogger Logger);

/// <summary>The exact version of a document just opened on a language server.</summary>
/// <param name="Uri">The document's absolute URI.</param>
/// <param name="LanguageId">The protocol language identifier.</param>
/// <param name="Version">The document version sent with the open notification.</param>
/// <param name="Text">The editor's current text, including unsaved edits.</param>
public sealed record LanguageServerDocument(string Uri, string LanguageId, int Version, string Text);

/// <summary>A running language server as a definition sees it, for requests and notifications it sends itself.</summary>
public interface ILanguageServerConnection
{
    /// <summary>Sends a request and waits for the server's answer.</summary>
    /// <param name="method">The protocol method.</param>
    /// <param name="parameters">The method's parameters, or null.</param>
    /// <param name="cancellation">Cancels the request.</param>
    /// <returns>The result, or null when the server answered with null.</returns>
    Task<JsonElement?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellation);

    /// <summary>Sends a notification, which has no answer.</summary>
    /// <param name="method">The protocol method.</param>
    /// <param name="parameters">The method's parameters, or null.</param>
    Task NotifyAsync(string method, JsonNode? parameters);

    /// <summary>Listens to a notification the server sends.</summary>
    /// <param name="method">The protocol method.</param>
    /// <param name="handler">Called with the notification's parameters.</param>
    /// <returns>The subscription; disposing it stops the calls.</returns>
    IDisposable OnNotification(string method, Action<JsonElement?> handler);
}

/// <summary>
/// A language server a brick offers: which files it serves, how to start it and how it is configured. An editor brick
/// that talks the protocol finds it through <see cref="ILanguageServerCatalog"/>.
/// </summary>
public abstract class LanguageServerDefinition
{
    /// <summary>Stable unique id; registering the same id again replaces the earlier definition.</summary>
    public abstract string Id { get; }

    /// <summary>What the server is called in menus and messages.</summary>
    public abstract string DisplayName { get; }

    /// <summary>The protocol's language ids the server handles, such as <c>csharp</c>.</summary>
    public abstract IReadOnlyList<string> LanguageIds { get; }

    /// <summary>The file extensions the server handles, with the dot, such as <c>.cs</c>.</summary>
    public abstract IReadOnlyList<string> FileExtensions { get; }

    /// <summary>Finds or acquires the server and says how to start it.</summary>
    /// <param name="context">The open folder and a logger.</param>
    /// <param name="cancellation">Cancels the lookup, such as a download.</param>
    /// <returns>The launch, or null when the server is unavailable, after saying why through the context's logger.</returns>
    public abstract Task<ProcessLaunch?> ResolveAsync(LanguageServerContext context, CancellationToken cancellation);

    /// <summary>The options sent with the protocol's initialize request.</summary>
    /// <param name="context">The open folder and a logger.</param>
    /// <returns>The options, or null for none.</returns>
    public virtual JsonNode? InitializationOptions(LanguageServerContext context) => null;

    /// <summary>The answer to the server's request for a configuration section.</summary>
    /// <param name="section">The section the server asked for, or null for the whole configuration.</param>
    /// <param name="context">The open folder and a logger.</param>
    /// <returns>The settings, or null for none.</returns>
    public virtual JsonNode? Configuration(string? section, LanguageServerContext context) => null;

    /// <summary>Called once the server accepted its initialization, for messages it needs before it works.</summary>
    /// <param name="connection">The running server.</param>
    /// <param name="context">The open folder and a logger.</param>
    /// <param name="cancellation">Cancels the work.</param>
    public virtual Task OnInitializedAsync(
        ILanguageServerConnection connection, LanguageServerContext context, CancellationToken cancellation) =>
        Task.CompletedTask;

    /// <summary>Runs after the standard open notification, for a server's additional document synchronization.</summary>
    /// <param name="connection">The initialized server connection.</param>
    /// <param name="context">The open folder and logger.</param>
    /// <param name="document">The exact document version sent to the server.</param>
    /// <param name="cancellation">Cancels the work when the server stops.</param>
    public virtual Task OnDocumentOpenedAsync(ILanguageServerConnection connection, LanguageServerContext context,
        LanguageServerDocument document, CancellationToken cancellation) => Task.CompletedTask;

    /// <summary>Called after the workspace's root or properties changed, such as a regenerated solution.</summary>
    /// <param name="connection">The running server.</param>
    /// <param name="context">The open folder and a logger.</param>
    /// <param name="cancellation">Cancels the work.</param>
    public virtual Task OnWorkspaceChangedAsync(
        ILanguageServerConnection connection, LanguageServerContext context, CancellationToken cancellation) =>
        Task.CompletedTask;

    /// <summary>Whether <see cref="AnalyzeWorkspaceAsync"/> can report the diagnostics of the whole open folder.</summary>
    /// <param name="context">The open folder and a logger.</param>
    public virtual bool CanAnalyzeWorkspace(LanguageServerContext context) => false;

    /// <summary>
    /// Makes a server publish the diagnostics of every file and completes once it has. The server is started for this
    /// call alone and stopped after it; it was initialized, but <see cref="OnInitializedAsync"/> did not run on it.
    /// </summary>
    /// <param name="connection">The server started for the analysis.</param>
    /// <param name="context">The open folder and a logger.</param>
    /// <param name="cancellation">Cancels the analysis.</param>
    public virtual Task AnalyzeWorkspaceAsync(
        ILanguageServerConnection connection, LanguageServerContext context, CancellationToken cancellation) =>
        Task.CompletedTask;

    /// <summary>Whether a diagnostic of the workspace analysis is shown, such as not one of a generated file.</summary>
    /// <param name="path">The absolute path of the file.</param>
    /// <param name="code">The code of the rule, or empty.</param>
    /// <param name="message">The message.</param>
    public virtual bool ReportsDiagnostic(string path, string code, string message) => true;
}

/// <summary>The language server definitions bricks contributed, which the bricks that run them read.</summary>
public interface ILanguageServerCatalog
{
    /// <summary>Every registered definition, in registration order.</summary>
    IReadOnlyList<LanguageServerDefinition> All { get; }

    /// <summary>Adds a definition; one with the same id is replaced.</summary>
    /// <param name="definition">The definition to add.</param>
    /// <returns>The registration; disposing it removes the definition unless a later registration replaced it.</returns>
    IDisposable Register(LanguageServerDefinition definition);

    /// <summary>The first registered definition that serves a file extension.</summary>
    /// <param name="extension">The extension, with or without the dot; the case is ignored.</param>
    /// <returns>The definition, or null when none serves it.</returns>
    LanguageServerDefinition? ForExtension(string extension);

    /// <summary>Raised after a definition was added, replaced or removed.</summary>
    event Action? Changed;
}
