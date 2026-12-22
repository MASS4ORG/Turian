namespace Gaya.Plugin.Turian;

/// <summary>
/// The Turian project as a workspace kind: a folder with an <c>Assets</c> folder opens through the project session,
/// after the user decides what happens to unsaved work. A project cannot close in place, so only another project
/// may take its window.
/// </summary>
/// <param name="services">Where the session, the unsaved-work guard and the application context are resolved.</param>
/// <param name="startupScene">The scene the command line named; the first project opened shows it.</param>
sealed class TurianWorkspaceKind(IServiceProvider services, string? startupScene = null) : IWorkspaceKind
{
    /// <summary>The identifier of the Turian project kind.</summary>
    public const string KindId = "turian.project";

    /// <summary>The score of a folder that is a sound project, above every general kind.</summary>
    public const int ProjectScore = 100;

    string? pendingScene = startupScene;

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public string DisplayName => "Turian Project";

    /// <summary>The score of an <c>Assets</c> folder without a brick manifest, still above the .NET kinds.</summary>
    public const int LooseProjectScore = 60;

    /// <inheritdoc />
    public int Detect(string folder)
    {
        if (ProjectValidator.Validate(folder).Any(static issue => issue.Severity == ProjectIssueSeverity.Error)
            || File.Exists(Path.Combine(folder, "ProjectSettings", "ProjectVersion.txt")))
        {
            return 0;
        }

        return File.Exists(Path.Combine(folder, ProjectManifest.DirectoryName,
            ProjectManifest.FileName))
            ? ProjectScore
            : LooseProjectScore;
    }

    /// <inheritdoc />
    public bool CanHandOver(IWorkspaceKind next) => next.Id == Id;

    /// <inheritdoc />
    public bool ReplacesDocuments => true;

    /// <inheritdoc />
    public void Open(WorkspaceOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var session = services.GetRequiredService<ProjectSession>();
        var scene = Interlocked.Exchange(ref pendingScene, null);

        // A script or a frame dump has no window to wait for: its project is open when startup returns.
        if (services.GetService<ApplicationContext>() is { Interactive: false })
        {
            session.Open(request.Folder, scene);
            return;
        }

        services.GetRequiredService<UnsavedChangesGuard>().Leave(StudioCommands.LeaveProjectQuestion,
            () => session.QueueOpen(request.Folder, scene));
    }
}
