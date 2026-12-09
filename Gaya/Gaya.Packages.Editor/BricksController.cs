using System.Collections.Concurrent;

namespace Gaya.Packages.Editor;

/// <summary>Whose bricks the Bricks panel manages.</summary>
public enum BrickScope
{
    /// <summary>The open workspace's, such as a game project's.</summary>
    Project,

    /// <summary>The studio's own, installed for the user into the application.</summary>
    Studio,
}

/// <summary>What the Bricks panel lists.</summary>
public enum BricksTab
{
    /// <summary>The bricks the project could use.</summary>
    Bricks,

    /// <summary>The registries the project takes bricks from.</summary>
    Registries,
}

/// <summary>One installed brick as the Bricks panel lists it.</summary>
/// <param name="Id">The brick id.</param>
/// <param name="Version">The installed version.</param>
/// <param name="DisplayName">The name shown to users, or null.</param>
/// <param name="Origin">How the brick reached the workspace.</param>
/// <param name="Source">The source as the manifest declares it.</param>
/// <param name="IsDirect">Whether the workspace installs it itself rather than another brick needing it.</param>
/// <param name="IsOverridden">Whether the per-user override chose its source.</param>
/// <param name="IsPrecast">Whether it ships prebuilt assemblies the host loads instead of compiling.</param>
[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
public sealed record BrickRow(string Id, string Version, string? DisplayName, PackageOrigin Origin, string Source,
    bool IsDirect, bool IsOverridden, bool IsPrecast);

/// <summary>
/// The state and actions behind the Bricks panel: what the studio or the open workspace installs, what depends on
/// what, and the install, update, remove and embed actions, each run as a background task so the editor stays
/// responsive. The panel draws this and holds no logic of its own.
/// </summary>
/// <param name="studio">The studio's own bricks, or null when the host has none.</param>
/// <param name="project">Supplies the open workspace, or null when the host has no workspaces.</param>
/// <param name="runner">Runs the actions in the background; the thread pool when null.</param>
/// <param name="logger">Receives failures the panel only summarises.</param>
/// <param name="localization">Translates every label, task name and message; English when null.</param>
public sealed partial class BricksController(IBrickWorkspace? studio, IProjectBricks? project, IBrickTaskRunner? runner = null,
    ILogger? logger = null, IShellLocalization? localization = null)
{
    readonly IBrickTaskRunner tasks = runner ?? new ThreadPoolBrickTaskRunner();
    readonly ILogger log = logger ?? NullLogger.Instance;
    readonly IShellLocalization shell = localization ?? EnglishShell.Instance;

    /// <summary>The language the panel and the task names are drawn in.</summary>
    internal IShellLocalization Shell => shell;

    /// <summary>Translates an authored English string.</summary>
    string T(string source) => shell.T(source);

    /// <summary>Translates an authored English pattern and fills in its numbered arguments.</summary>
    string T(string source, params object?[] args) => shell.T(source, args);

    // Actions change the same manifest, lock file and brick folders and each ends by publishing what it resolved, so
    // they take turns: one that overlapped another could resolve a half-written workspace and publish it last.
    readonly SemaphoreSlim turn = new(1, 1);
    readonly ConcurrentDictionary<IBrickWorkspace, WorkspaceSnapshot> snapshots = new(ReferenceEqualityComparer.Instance);
    int pending;
    int refreshes;
    IReadOnlyList<ResolvedPackage> installed = [];
    IReadOnlyList<RegistryListing> registryListings = [];
    string? registryRoot;

    /// <summary>What the last <see cref="Refresh"/> found, dependencies first.</summary>
    public IReadOnlyList<BrickRow> Rows { get; private set; } = [];

    /// <summary>
    /// Every brick the workspace could use: installed ones, enabled or not, and available ones from the built-in
    /// bricks, the shared store and, once <see cref="RefreshRegistriesAsync"/> has run, the registries.
    /// </summary>
    public IReadOnlyList<CatalogBrick> Catalog { get; private set; } = [];

    /// <summary>The shared store whose downloaded bricks the catalog lists.</summary>
    public PackageStore Store { get; set; } = new(PackageStore.DefaultRoot());

    /// <summary>The id of the brick selected in the panel.</summary>
    public string? Selected { get; set; }

    /// <summary>The name of the registry selected in the panel; empty for a new one.</summary>
    public string? SelectedRegistry { get; set; }

    /// <summary>What the panel lists.</summary>
    public BricksTab Tab { get; set; }

    /// <summary>Whose bricks are managed; a cached view is reused when available.</summary>
    public BrickScope Scope
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            Selected = null;
            SelectedRegistry = null;
            TrimSnapshots();
            if (Workspace is { } workspace && snapshots.TryGetValue(workspace, out var snapshot))
            {
                Show(snapshot, workspace);
            }
            else
            {
                Refresh();
            }
        }
    }

    /// <summary>Whether the host has studio bricks to manage.</summary>
    public bool HasStudio => studio is not null;

    /// <summary>The bricks the last <see cref="Refresh"/> resolved, dependencies first.</summary>
    public IReadOnlyList<ResolvedPackage> Installed => installed;

    /// <summary>The workspace of the current <see cref="Scope"/>, or null when there is none.</summary>
    public IBrickWorkspace? Workspace => WorkspaceOf(Scope);

    /// <summary>The workspace of a scope, or null when the host has none.</summary>
    /// <param name="scope">The scope.</param>
    /// <returns>The studio's or the open project's workspace.</returns>
    public IBrickWorkspace? WorkspaceOf(BrickScope scope) => scope == BrickScope.Studio ? studio : project?.Workspace;

    /// <summary>
    /// Where a brick installs: the current scope when the brick accepts it, else the other one it accepts, so a
    /// studio-only brick found while managing a project goes to the studio.
    /// </summary>
    /// <param name="brick">The brick.</param>
    /// <returns>The scope whose workspace should use it.</returns>
    public BrickScope ScopeFor(CatalogBrick brick)
    {
        ArgumentNullException.ThrowIfNull(brick);
        foreach (var scope in (BrickScope[])[Scope, BrickScope.Studio, BrickScope.Project])
        {
            if (WorkspaceOf(scope) is { } workspace && brick.Accepts(workspace))
            {
                return scope;
            }
        }

        return Scope;
    }

    /// <summary>The registries the workspace takes bricks from, the public one last.</summary>
    public IReadOnlyList<ScopedRegistry> Registries { get; private set; } = [];

    /// <summary>Changes whenever the lists were rebuilt, so a view of a selection knows to refresh.</summary>
    public int Revision { get; private set; }

    /// <summary>What went wrong with the last resolve or action; null when it went well.</summary>
    public string? Error { get; private set; }

    /// <summary>Whether an action is running or waiting for its turn.</summary>
    public bool IsBusy => Volatile.Read(ref pending) > 0;

    /// <summary>How many actions wait for the running one to end; actions run one at a time, in request order.</summary>
    public int QueuedOperations => Math.Max(0, Volatile.Read(ref pending) - 1);

    /// <summary>Whether a workspace is open.</summary>
    public bool HasProject => project?.Workspace is not null;

    /// <summary>Whether the current <see cref="Scope"/> has a workspace to manage.</summary>
    public bool HasWorkspace => Workspace is not null;

    /// <summary>Raised when <see cref="Rows"/>, <see cref="Error"/> or <see cref="IsBusy"/> changed, from any thread.</summary>
    public event Action? Changed;

    /// <summary>
    /// Raised, from any thread, with what went wrong when an action fails or the workspace stops resolving; the
    /// message is logged as well, so a view only needs to show it briefly.
    /// </summary>
    public event Action<string>? Problem;

    string? lastResolveError;

    sealed record WorkspaceSnapshot(IReadOnlyList<ResolvedPackage> Installed, IReadOnlyList<BrickRow> Rows,
        IReadOnlyList<CatalogBrick> Catalog, IReadOnlyList<ScopedRegistry> Registries, string? Error,
        IReadOnlyList<RegistryListing> RegistryListings);

    /// <summary>Logs a failure and tells the views about it.</summary>
    void Report(string message, string? label = null)
    {
        if (label is null)
        {
            log.LogError("Bricks: {Message}", message);
        }
        else
        {
            log.LogError("{Label} failed: {Message}", label, message);
        }

        Problem?.Invoke(message);
    }

    /// <summary>Validates, saves and resolves the workspace's edited brick manifest.</summary>
    /// <param name="manifest">The edited manifest; a copy is saved.</param>
    /// <returns>Whether the manifest was saved.</returns>
    public Task<bool> SaveSettingsAsync(ProjectManifest manifest)
    {
        var snapshot = JsonSerializer.Deserialize<ProjectManifest>(
            JsonSerializer.Serialize(manifest, PackageJson.Options), PackageJson.Options)!;
        return RunAsync(T("Save brick settings"), workspace => workspace.SaveManifest(snapshot));
    }

    /// <summary>Whether text is a registry address rather than a name: a URL, a host with a dot or port, or a folder.</summary>
    static bool LooksLikeAddress(string text) =>
        text.Contains("://", StringComparison.Ordinal) || text.Contains('.') || text.Contains(':') || Directory.Exists(text);

    /// <summary>
    /// Writes a registry into the project, replacing the one of the same name, or the one it was renamed from. Only the
    /// address is required: its name and keys are discovered, and empty scope filters accept all brick names.
    /// </summary>
    /// <param name="previousName">The name the registry had when it was opened, or null for a new one.</param>
    /// <param name="registry">The registry as edited.</param>
    /// <returns>Whether the registry was saved.</returns>
    public Task<bool> SaveRegistryAsync(string? previousName, ScopedRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var typed = new ScopedRegistry
        {
            Name = registry.Name.Trim(),
            Url = registry.Url.Trim(),
            Mirrors = registry.Mirrors?.Select(s => s.Trim()).Where(s => s.Length > 0).ToList() is { Count: > 0 } mirrors ? mirrors : null,
            Scopes = [.. registry.Scopes.Select(s => s.Trim()).Where(s => s.Length > 0)],
            Keys = [.. registry.Keys.Select(s => s.Trim()).Where(s => s.Length > 0)],
            AllowUnsigned = registry.AllowUnsigned,
        };
        // An address typed into the name field, beside a name typed into the address field, is a swap.
        if (LooksLikeAddress(typed.Name) && !LooksLikeAddress(typed.Url))
        {
            (typed.Url, typed.Name) = (typed.Name, typed.Url);
        }

        var before = SelectedRegistry;
        return RefreshCatalogAfter(RunAsync(T("Save registry {0}", typed.Name.Length > 0 ? typed.Name : typed.Url), workspace =>
        {
            if (typed.Name.Contains("://", StringComparison.Ordinal))
            {
                throw new PackageException(T("\"{0}\" is an address: put it under Url and leave Name empty.", typed.Name));
            }

            registry = RegistryDiscovery.CompleteAsync(typed).GetAwaiter().GetResult();
            foreach (var key in registry.Keys.Where(k => !typed.Keys.Contains(k)))
            {
                log.LogInformation("Registry {Registry}: trusting key {Fingerprint} it publishes", registry.Name,
                    SshSignature.Fingerprint(key));
            }

            if (registry.Name != previousName && workspace.Registries().Any(r => r.Name == registry.Name))
            {
                throw new PackageException(T("A registry named {0} already exists.", registry.Name));
            }

            workspace.AddRegistry(registry);
            if (previousName is not null && previousName != registry.Name)
            {
                _ = workspace.RemoveRegistry(previousName);
            }

            if (SelectedRegistry == before)
            {
                SelectedRegistry = registry.Name;
            }
        }, applyToProject: false));
    }

    /// <summary>Stops the project taking bricks from a registry, and lists the catalog without its bricks.</summary>
    /// <param name="name">The registry's name.</param>
    /// <returns>Whether the project declared it.</returns>
    public Task<bool> RemoveRegistryAsync(string name) =>
        RefreshCatalogAfter(RunAsync(T("Remove registry {0}", name), workspace =>
        {
            if (!workspace.RemoveRegistry(name))
            {
                throw new PackageException(T("The workspace does not declare registry {0}.", name));
            }

            if (SelectedRegistry == name)
            {
                SelectedRegistry = null;
            }
        }, applyToProject: false));

    /// <summary>After a registry changed, reads the registries again so the catalog lists what they now offer.</summary>
    async Task<bool> RefreshCatalogAfter(Task<bool> change)
    {
        var changed = await change.ConfigureAwait(false);
        if (changed)
        {
            await RefreshRegistriesAsync().ConfigureAwait(false);
        }

        return changed;
    }

    /// <summary>The installed brick selected in the panel, or null.</summary>
    public ResolvedPackage? SelectedBrick => installed.FirstOrDefault(p => p.Id == Selected);

    /// <summary>The active workspace's folder, or null; a view of a selection acts only while this is still its own.</summary>
    public string? WorkspaceRoot => Workspace?.Root;

    /// <summary>The bricks that declare a dependency on <paramref name="id"/>: why it is installed besides the manifest.</summary>
    /// <param name="id">The brick id.</param>
    /// <returns>The ids of the dependents.</returns>
    public IReadOnlyList<string> RequiredBy(string id) =>
        [.. installed.Where(p => p.Manifest.Dependencies.ContainsKey(id)).Select(static p => p.Id)];

    /// <summary>Reads the workspace's bricks again.</summary>
    public void Refresh()
    {
        TrimSnapshots();
        if (Workspace is not { } workspace)
        {
            Publish([], null);
            return;
        }

        try
        {
            Publish(workspace.Resolve(), null);
            lastResolveError = null;
        }
        catch (PackageException ex)
        {
            Publish([], ex.Message);
            // Every redraw may refresh; the same broken workspace is reported once, not on each refresh.
            if (ex.Message != lastResolveError)
            {
                lastResolveError = ex.Message;
                Report(ex.Message);
            }
        }
    }

    /// <summary>Installs a brick: declares it in the manifest, resolves, and brings the open project in line.</summary>
    /// <param name="id">The brick id.</param>
    /// <param name="source">The source; the built-in copy, else any registry version, when empty.</param>
    /// <returns>Whether the brick was installed.</returns>
    public Task<bool> InstallAsync(string id, string? source) =>
        RunAsync(T("Install brick {0}", id), workspace =>
            workspace.Add(id.Trim(), string.IsNullOrWhiteSpace(source) ? null : source.Trim()));

    /// <summary>
    /// Makes the workspace the brick belongs in use a catalog brick, fetching it from the origin this client knows
    /// for it. A brick of the other scope goes to that scope's workspace, and the panel moves there.
    /// </summary>
    /// <param name="brick">The brick to use.</param>
    /// <returns>Whether the brick is in use.</returns>
    public async Task<bool> EnableAsync(CatalogBrick brick)
    {
        ArgumentNullException.ThrowIfNull(brick);
        if (EnableProblem(brick) is { } problem)
        {
            Publish(installed, problem);
            Report(problem);
            return false;
        }

        var scope = ScopeFor(brick);
        var source = string.IsNullOrWhiteSpace(brick.InstallSource) ? null : brick.InstallSource.Trim();
        var enabled = await RunAsync(T("Install brick {0}", brick.Id), workspace => workspace.Add(brick.Id, source),
            target: WorkspaceOf(scope)).ConfigureAwait(false);
        if (enabled && scope != Scope)
        {
            Scope = scope;
            Selected = brick.Id;
        }

        return enabled;
    }

    /// <summary>Why a brick cannot be enabled as it is known, or null when it can.</summary>
    string? EnableProblem(CatalogBrick brick) => brick.InstallSource is null && !brick.IsBuiltin
        ? T("{0} was downloaded before its origin was recorded; refresh the registries or add it from its source.", brick.Id)
        : null;

    /// <summary>Makes the project use a brick from a folder, a <c>.brick</c> file or a git repository.</summary>
    /// <param name="spec">The source: <c>file:&lt;path&gt;</c> or <c>git+&lt;url&gt;[#ref]</c>.</param>
    /// <returns>Whether the brick is in use.</returns>
    public Task<bool> AddFromSourceAsync(string spec) =>
        RunAsync(T("Add brick from {0}", spec), workspace => workspace.AddFromSource(spec.Trim(), Store));

    /// <summary>Stops the project using a brick without deleting it from this machine.</summary>
    /// <param name="id">The brick id.</param>
    /// <returns>Whether the project stopped declaring it.</returns>
    public Task<bool> DisableAsync(string id) => RunAsync(T("Disable brick {0}", id), workspace => workspace.Disable(id));

    /// <summary>
    /// Deletes a brick from this machine: a local brick moves to the project's trash, a downloaded one leaves the
    /// shared store, which every project on the machine reads.
    /// </summary>
    /// <param name="id">The brick id.</param>
    /// <returns>Whether the brick was deleted.</returns>
    public Task<bool> UninstallAsync(string id) =>
        RunAsync(T("Uninstall brick {0}", id), workspace =>
        {
            if (installed.FirstOrDefault(p => p.Id == id) is { Origin: PackageOrigin.Embedded })
            {
                if (!workspace.Remove(id))
                {
                    throw new PackageException(T("{0} is not installed.", id));
                }

                return;
            }

            if (installed.Any(p => p.Id == id))
            {
                throw new PackageException(T("{0} is in use; disable it before uninstalling it.", id));
            }

            if (Store.Remove(id) == 0)
            {
                throw new PackageException(T("{0} is not in the shared store.", id));
            }
        }, applyToProject: installed.Any(p => p.Id == id && p.Origin == PackageOrigin.Embedded));

    /// <summary>Refreshes registry offers and restores the workspace; unresolved bricks remain reported in <see cref="Error"/>.</summary>
    /// <returns>A task that completes when the catalog is updated.</returns>
    public async Task RefreshRegistriesAsync()
    {
        if (Workspace is not { } workspace)
        {
            return;
        }

        // The search takes as long as the network does, so it runs outside the turn; only the restore and the
        // publication it ends with are serialized with the other actions.
        var generation = Interlocked.Increment(ref refreshes);
        var found = await ListRegistriesAsync(workspace).ConfigureAwait(false);
        Enqueue();
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsCurrent(workspace, generation))
            {
                return;
            }

            registryListings = found.Bricks;
            registryRoot = workspace.Root;
            SaveRegistryCache(workspace.Root);
            foreach (var problem in found.Problems)
            {
                log.LogWarning("{Problem}", problem);
            }

            _ = await RunInTurnAsync(T("Restore refreshed bricks"), workspace, static current => current.Restore(), applyToProject: true)
                .ConfigureAwait(false);
            if (IsCurrent(workspace, generation))
            {
                Publish(installed, Error ?? (found.Problems.Count > 0 ? string.Join('\n', found.Problems) : null));
            }
        }
        finally
        {
            _ = turn.Release();
            Dequeue();
        }
    }

    /// <summary>
    /// Whether a refresh that began on <paramref name="workspace"/> still owns the panel: no newer refresh was
    /// requested, and the workspace was not closed or replaced, such as by a scope switch.
    /// </summary>
    bool IsCurrent(IBrickWorkspace workspace, int generation) =>
        generation == Volatile.Read(ref refreshes) && ReferenceEquals(Workspace, workspace);

    /// <summary>Removes a brick, preserving embedded sources in the project's trash.</summary>
    /// <param name="id">The brick id.</param>
    /// <returns>Whether the brick was removed.</returns>
    public Task<bool> RemoveAsync(string id) =>
        RunAsync(T("Remove brick {0}", id), workspace =>
        {
            if (!workspace.Remove(id))
            {
                throw new PackageException(T("The workspace does not declare or embed {0}.", id));
            }
        });

    /// <summary>Moves git bricks to their newest commit.</summary>
    /// <param name="ids">The bricks to update; all of them when empty.</param>
    /// <returns>Whether the update succeeded.</returns>
    public Task<bool> UpdateAsync(params string[] ids) =>
        RunAsync(ids.Length == 0 ? T("Update bricks") : T("Update brick {0}", string.Join(", ", ids)),
            workspace => workspace.Update(ids));

    /// <summary>Fetches every brick the project needs.</summary>
    /// <returns>Whether every brick resolved.</returns>
    public Task<bool> RestoreAsync() => RunAsync(T("Restore bricks"), static workspace => workspace.Restore());

    /// <summary>Copies an installed brick into the project as a writable fork.</summary>
    /// <param name="id">The brick id.</param>
    /// <returns>Whether the brick was embedded.</returns>
    public Task<bool> EmbedAsync(string id) => RunAsync(T("Embed brick {0}", id), workspace => workspace.Embed(id));

    /// <summary>Goes back from a brick's local fork to its global version, keeping the fork in the project's trash.</summary>
    /// <param name="id">The brick id.</param>
    /// <returns>Whether the brick is global again.</returns>
    public Task<bool> RevertAsync(string id) => RunAsync(T("Revert brick {0} to global", id), workspace => workspace.Revert(id));

    /// <summary>Switches between a published twin and an editable source fork.</summary>
    /// <param name="id">The source or twin brick id.</param>
    /// <param name="toSource">Whether to use editable source.</param>
    /// <returns>Whether the workspace changed form successfully.</returns>
    public Task<bool> SwapAsync(string id, bool toSource) => RunAsync(T("Swap brick {0}", id), workspace =>
    {
        if (workspace is not IBrickTwinWorkspace twins)
        {
            throw new PackageException(T("This workspace does not support bake twins."));
        }

        twins.Swap(id, toSource);
    });

    /// <summary>
    /// Copies assets of an installed brick into the project's <c>Assets/&lt;last id segment&gt;</c> folder under new ids,
    /// detached from the brick.
    /// </summary>
    /// <param name="id">The brick id.</param>
    /// <param name="assets">The assets to copy, relative to the brick folder.</param>
    /// <returns>Whether the assets were copied.</returns>
    public Task<bool> CopyAssetsAsync(string id, IReadOnlyCollection<string> assets) =>
        RunAsync(T("Copy assets of {0}", id), workspace => workspace.CopyAssets(id, assets, id.Split('.')[^1]),
            applyToProject: false);

    // Runs one action on the current workspace, or on target when the action belongs to the other scope.
    async Task<bool> RunAsync(string label, Action<IBrickWorkspace> work, bool applyToProject = true,
        IBrickWorkspace? target = null)
    {
        if ((target ?? Workspace) is not { } workspace)
        {
            var missing = Scope == BrickScope.Studio ? T("This host has no studio bricks.") : T("Open a project first.");
            Publish(installed, missing);
            Report(missing, label);
            return false;
        }

        Enqueue();
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            return await RunInTurnAsync(label, workspace, work, applyToProject).ConfigureAwait(false);
        }
        finally
        {
            _ = turn.Release();
            Dequeue();
        }
    }

    // Runs one action while holding the turn.
    async Task<bool> RunInTurnAsync(string label, IBrickWorkspace workspace, Action<IBrickWorkspace> work, bool applyToProject)
    {
        string? failure = null;
        var succeeded = await tasks.RunAsync(label, () =>
        {
            try
            {
                ApplyWork(workspace, work, applyToProject);
            }
            catch (PackageException ex)
            {
                failure = ex.Message;
                // The message says what is wrong and what to do; a stack trace would only bury it.
                Report(ex.Message, label);
                throw;
            }

            workspace.Changed(applyToProject);
        }).ConfigureAwait(false);

        if (!succeeded && failure is null)
        {
            // The task runner logged the exception itself; the views still need to hear that the action failed.
            log.LogWarning("{Label} did not complete", label);
            Problem?.Invoke(T("{0} failed; the log has the details.", label));
        }

        _ = snapshots.TryRemove(workspace, out _);

        // The panel moved on to another workspace while this ran: what it resolved is not the panel's to show.
        if (!ReferenceEquals(Workspace, workspace))
        {
            return succeeded;
        }

        Refresh();
        if (!succeeded)
        {
            Publish(installed, failure ?? T("{0} failed", label));
        }

        return succeeded;
    }

    void Publish(IReadOnlyList<ResolvedPackage> bricks, string? error)
    {
        var workspace = Workspace;
        installed = bricks;
        LoadRegistryCache(workspace?.Root);
        Catalog = workspace is null ? [] : BuildCatalog(workspace, bricks);
        Rows =
        [
            .. bricks.Select(p => new BrickRow(p.Id, p.Version.ToString(), p.Manifest.DisplayName, p.Origin, p.Source,
                p.Depth == 1, p.IsOverridden, workspace?.IsPrecast(p) ?? false)),
        ];
        Registries = workspace is null ? [] : ReadRegistries(workspace);
        Error = error;
        if (Selected is not null && Catalog.All(b => b.Id != Selected))
        {
            Selected = null;
        }

        if (workspace is not null)
        {
            snapshots[workspace] = new WorkspaceSnapshot(installed, Rows, Catalog, Registries, Error, registryListings);
        }

        Revision++;
        Changed?.Invoke();
    }

    void Show(WorkspaceSnapshot snapshot, IBrickWorkspace workspace)
    {
        installed = snapshot.Installed;
        Rows = snapshot.Rows;
        Catalog = snapshot.Catalog;
        Registries = snapshot.Registries;
        Error = snapshot.Error;
        registryListings = snapshot.RegistryListings;
        registryRoot = workspace.Root;
        Selected = null;
        SelectedRegistry = null;
        Revision++;
        Changed?.Invoke();
    }

    void TrimSnapshots()
    {
        var currentProject = WorkspaceOf(BrickScope.Project);
        foreach (var cached in snapshots.Keys)
        {
            if (!ReferenceEquals(cached, studio) && !ReferenceEquals(cached, currentProject))
            {
                _ = snapshots.TryRemove(cached, out _);
            }
        }
    }

    void Enqueue()
    {
        _ = Interlocked.Increment(ref pending);
        Changed?.Invoke();
    }

    void Dequeue()
    {
        _ = Interlocked.Decrement(ref pending);
        Changed?.Invoke();
    }
}
