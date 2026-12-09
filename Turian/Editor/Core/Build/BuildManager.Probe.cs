namespace Turian.Editor.Core;

public sealed partial class BuildManager
{
    // ── Load check ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Checks a compiled user assembly, given the project's settings and its path, before it is loaded; <c>false</c>
    /// keeps the previously loaded assembly. Studio sets it. Unset, a compile loads as soon as it succeeds, and a failed
    /// compile is not replaced by the last working scripts.
    /// </summary>
    public Func<BuildAppSettings, string, CancellationToken, Task<bool>>? Probe { get; set; }

    async Task<string> CompileIntoInactiveSlot(bool forceRecompile)
    {
        RequireProjectLoaded("compile");

        var compiler = new CompileUserCode(settings, logger, slotManager.InactiveSlotDirectory, forceRecompile,
            slotManager.ActiveSlotDirectory,
            EditorAssembliesOptional);
        return await compiler.ExecuteAsync().ConfigureAwait(false);
    }

    // The assembly to load after a compile: the new one when the probe accepts it, else the last working one when
    // nothing is loaded yet. Otherwise the compile's own failure, or a rejection, surfaces and the loaded scripts stay.
    async Task<string> CompileAcceptedAsync(bool forceRecompile, CancellationToken cancellationToken)
    {
        string compiled;
        try
        {
            compiled = await CompileIntoInactiveSlot(forceRecompile).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException && CanFallBack())
        {
            // Logged before the fallback, so a failed compile is never reported as a silent success.
            logger.LogError("Script compile failed: {Reason}", error.Message);
            if (await LastWorkingAssemblyAsync(cancellationToken).ConfigureAwait(false) is { } last)
            {
                return last;
            }

            throw;
        }

        if (Probe is null || await Probe(settings, compiled, cancellationToken).ConfigureAwait(false))
        {
            return compiled;
        }

        if (CanFallBack() && await LastWorkingAssemblyAsync(cancellationToken).ConfigureAwait(false) is { } fallback)
        {
            return fallback;
        }

        throw new InvalidOperationException("The scripts failed the load check. Previous assembly retained.");
    }

    bool CanFallBack() => Probe is not null && slotManager.LoadedAssemblyPath is null;

    async Task<string?> LastWorkingAssemblyAsync(CancellationToken cancellationToken)
    {
        var last = slotManager.LastWorkingAssemblyPath;
        if (last is null || Probe is null || !await Probe(settings, last, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        logger.LogWarning("Using the last working scripts.");
        return last;
    }
}
