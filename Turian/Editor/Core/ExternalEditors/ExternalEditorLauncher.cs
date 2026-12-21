namespace Turian.Editor.Core;

/// <summary>
/// Opens a project or a file in the editor the user chose, never blocking the caller. Without a chosen editor it
/// hands the file to the operating system's default program and, once, hints that an editor can be configured; a
/// failure to start becomes a notification instead of an exception.
/// </summary>
[InternalService(InternalServiceLifetime.Singleton)]
public sealed class ExternalEditorLauncher(
    IExternalEditorRegistry registry,
    EditorNotifications notifications,
    ILogger log)
{
    /// <summary>Where the preferences keep the editor choice, named in failure notifications.</summary>
    public const string SettingsPath = "External Tools / External Editor";

    /// <summary>Starts the default handler; replaceable so the fallback can run without a desktop.</summary>
    internal Func<string, Task> OpenWithSystem { get; set; } = OpenWithSystemDefaultAsync;

    int hinted;
    int reportedBuiltInMissing;

    /// <summary>The editor to open things with, or <c>null</c> to use the operating system's default program.</summary>
    public ExternalEditorSelection? Selection { get; set; }

    /// <summary>Whether the user chose Gaya's own editor for code and text files; it needs no <see cref="Selection"/>.</summary>
    public bool PrefersBuiltInEditor { get; set; }

    /// <summary>Tells the user, once, that the built-in editor is chosen but its brick is not installed.</summary>
    public void ReportBuiltInEditorMissing()
    {
        if (Interlocked.Exchange(ref reportedBuiltInMissing, 1) == 0)
        {
            notifications.Post(new EditorNotification(
                "The built-in editor brick is not installed, so the system program opened the file. "
                + "Install the text editor brick or choose another editor.", SettingsPath: SettingsPath));
        }
    }

    /// <summary>Opens <paramref name="context"/> and reports what happened.</summary>
    /// <param name="context">What to open.</param>
    /// <param name="cancellationToken">Stops waiting for the editor to confirm it started.</param>
    /// <returns>Whether an editor started; failures are also posted as notifications.</returns>
    public async Task<bool> OpenAsync(EditorContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (Selection is not { } selection)
        {
            return await OpenWithDefaultAsync(context).ConfigureAwait(false);
        }

        if (registry.Find(selection.EditorId) is not { } editor)
        {
            return Fail($"The external editor '{selection.EditorId}' is not available. Choose another editor.");
        }

        if (!File.Exists(selection.Executable))
        {
            return Fail($"{editor.DisplayName} was not found at {selection.Executable}. Choose the editor again.");
        }

        try
        {
            await editor.OpenAsync(selection.ToInstallation(editor.DisplayName), context, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or System.ComponentModel.Win32Exception or IOException
                                              or UnauthorizedAccessException)
        {
            log.LogDebug(exception, "Opening {Editor} failed", editor.DisplayName);
            return Fail(exception is InvalidOperationException
                ? exception.Message
                : $"{editor.DisplayName} could not be started: {exception.Message}");
        }
    }

    /// <summary>Opens a file with the program the operating system associates with it, whatever editor is chosen.</summary>
    /// <param name="path">Path of the file.</param>
    /// <returns>Whether a program started; a failure is also posted as a notification.</returns>
    public async Task<bool> OpenWithSystemAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return await StartWithSystemAsync(path, $"No program could open {Path.GetFileName(path)}.")
            .ConfigureAwait(false);
    }

    async Task<bool> StartWithSystemAsync(string target, string failure)
    {
        try
        {
            await OpenWithSystem(target).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException
                                              or InvalidOperationException or UnauthorizedAccessException)
        {
            log.LogDebug(exception, "No program opened {Path}", target);
            return Fail(failure);
        }
    }

    async Task<bool> OpenWithDefaultAsync(EditorContext context)
    {
        var target = context.File ?? context.Target(solutionAware: false);
        if (!await StartWithSystemAsync(
                target, $"No program could open {Path.GetFileName(target)}. Choose an external editor.")
            .ConfigureAwait(false))
        {
            return false;
        }

        if (Interlocked.Exchange(ref hinted, 1) == 0)
        {
            notifications.Post(new EditorNotification(
                "Opened with the system default program. Choose an external editor to open code in your IDE.",
                SettingsPath: SettingsPath));
        }

        return true;
    }

    bool Fail(string message)
    {
        log.LogWarning("{Message}", message);
        notifications.Post(new EditorNotification(message, IsError: true, SettingsPath: SettingsPath));
        return false;
    }

    static Task OpenWithSystemDefaultAsync(string path) => Task.Run(() =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose());
}
