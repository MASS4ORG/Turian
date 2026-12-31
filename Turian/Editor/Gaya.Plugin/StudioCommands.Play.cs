namespace Gaya.Plugin.Turian;

static partial class StudioCommands
{
    static void RegisterPlay(IPluginContext context)
    {
        Add(context, MenuIds.Project, "3", 2, new CommandDescriptor(
            "gaya.turian.play", L("Run: Play"),
            TogglePlay,
            static sp => PlayActive(sp) || HasProject(sp))
        { DynamicLabel = static sp => Translate(sp, PlayActive(sp) ? L("Stop") : L("Play")) });
        Add(context, MenuIds.Project, "3", 3, new CommandDescriptor(
            "gaya.turian.playStartupScene", L("Run: Play Startup Scene"),
            PlayStartupScene,
            HasProject)
        { DynamicLabel = Localized("Play Startup Scene") });

        context.Shortcuts.Add(new KeyBinding("gaya.turian.play", KeyboardKey.F5));
        context.Shortcuts.Add(new KeyBinding("gaya.turian.playPause", KeyboardKey.F6));
        context.Shortcuts.Add(new KeyBinding("gaya.turian.playStep", KeyboardKey.F10));
    }

    static void RegisterPlayControls(IPluginContext context)
    {
        Add(context, MenuIds.Project, "3", 4, new CommandDescriptor(
            "gaya.turian.playPause", L("Run: Pause / Resume"),
            TogglePause,
            static sp => PlayActive(sp))
        {
            DynamicLabel = static sp => Translate(sp, ActivePlayState(sp) == PlayState.Paused ? L("Resume") : L("Pause"))
        });

        Add(context, MenuIds.Project, "3", 5, new CommandDescriptor(
            "gaya.turian.playStep", L("Run: Step Frame"),
            static sp => StepFrame(sp),
            static sp => ActivePlayState(sp) == PlayState.Paused)
        { DynamicLabel = Localized("Step Frame") });
    }

    /// <summary>
    /// Starts or stops the in-process session. Edits are written first so the copy the session runs
    /// loads the same assets that are on disk, and nothing starts while a document cannot be written.
    /// With no scene open it plays the startup scene instead.
    /// </summary>
    static void TogglePlay(IServiceProvider services)
    {
        if (!PlayActive(services) && services.GetRequiredService<SceneTreeController>().CurrentSceneRoot is null)
        {
            PlayStartupScene(services);
            return;
        }

        FocusGamePanel(services, starting: !PlayActive(services));
        if (services.GetService<StudioPlayProcessSession>() is { } processPlay)
        {
            if (processPlay.IsActive)
            {
                RunProcessTask(services, L("Stopping Play"), _ => processPlay.StopAsync());
                return;
            }
            // The session gets a copy of the edited scene, saved or not; it reads every other asset from disk.
            if (!SaveBefore(services, "play", services.GetRequiredService<SceneTreeController>().CurrentAsset?.Id))
            {
                services.GetRequiredService<GamePlayFocus>().Stopped();
                return;
            }
            StartProcessPlay(services, processPlay);
            return;
        }

        var playMode = services.GetRequiredService<PlayModeService>();
        if (playMode.IsActive)
        {
            playMode.Stop();
            return;
        }

        if (!SaveBefore(services, "play"))
        {
            services.GetRequiredService<GamePlayFocus>().Stopped();
            return;
        }

        if (!playMode.Start())
        {
            services.GetRequiredService<GamePlayFocus>().Stopped();
            services.GetRequiredService<ILogger>().LogWarning("Cannot play: open a scene first");
        }
    }

    static void PlayStartupScene(IServiceProvider services)
    {
        var processPlay = services.GetService<StudioPlayProcessSession>();
        var playMode = services.GetRequiredService<PlayModeService>();
        if (PlayActive(services) || !SaveBefore(services, "play"))
        {
            return;
        }

        if (!services.GetRequiredService<ProjectSession>().OpenStartupScene())
        {
            return;
        }

        FocusGamePanel(services, starting: true);
        if (processPlay is not null)
        {
            StartProcessPlay(services, processPlay);
            return;
        }
        if (!playMode.Start())
        {
            services.GetRequiredService<GamePlayFocus>().Stopped();
            services.GetRequiredService<ILogger>().LogWarning("Cannot play the startup scene");
        }
    }

    static void StartProcessPlay(IServiceProvider services, StudioPlayProcessSession processPlay)
    {
        var root = services.GetRequiredService<SceneTreeController>().EditorSceneRoot;
        if (root is null)
        {
            services.GetRequiredService<ILogger>().LogWarning("Cannot play: open a scene first");
            return;
        }

        string scene;
        try
        {
            scene = Serializer.Serialize(root);
        }
        catch (Exception exception)
        {
            services.GetRequiredService<ILogger>().LogError(exception, "Cannot copy the scene for Play");
            return;
        }
        var documentId = services.GetRequiredService<IDocumentService>().Active?.Id;
        var sceneId = services.GetRequiredService<SceneTreeController>().CurrentAsset?.Id;
        RunProcessTask(services, L("Starting Play"), cancellation => processPlay.StartFromEditorAsync(
            services.GetRequiredService<SettingsService>(), scene, documentId, sceneId, cancellationToken: cancellation));
    }

    static bool SaveBefore(IServiceProvider services, string action, Guid? except = null) =>
        services.GetRequiredService<UnsavedWork>().SaveBefore(action, except);

    static void FocusGamePanel(IServiceProvider services, bool starting) =>
        services.GetRequiredService<GamePlayFocus>().Focus(starting);

    static void TogglePause(IServiceProvider services)
    {
        if (services.GetService<StudioPlayProcessSession>() is { IsActive: true } processPlay)
        {
            RunProcessTask(services, L("Updating Play"), _ => processPlay.SetPausedAsync(processPlay.State == PlayState.Playing));
            return;
        }
        var playMode = services.GetRequiredService<PlayModeService>();
        if (playMode.State == PlayState.Playing)
        {
            playMode.Pause();
        }
        else
        {
            playMode.Resume();
        }
    }

    static void StepFrame(IServiceProvider services)
    {
        if (services.GetService<StudioPlayProcessSession>() is { IsActive: true } processPlay)
        {
            RunProcessTask(services, L("Stepping Play"), _ => processPlay.StepAsync());
            return;
        }

        services.GetRequiredService<PlayModeService>().StepFrame();
    }

    static bool PlayActive(IServiceProvider services) =>
        services.GetService<StudioPlayProcessSession>()?.IsActive == true
        || services.GetRequiredService<PlayModeService>().IsActive;

    static PlayState ActivePlayState(IServiceProvider services) =>
        services.GetService<StudioPlayProcessSession>() is { IsActive: true } processPlay
            ? processPlay.State : services.GetRequiredService<PlayModeService>().State;

    static void RunProcessTask(IServiceProvider services, string label, Func<CancellationToken, Task> action) =>
        services.GetRequiredService<BackgroundTaskRunner>().Run(new BackgroundTaskSpec
        {
            Label = label,
            Kind = BackgroundTaskKind.Build,
            Locks = EditorLocks.Project,
            Policy = DuplicatePolicy.Drop,
        }, async (progress, cancellation) =>
        {
            // The label is already the task's title, so the note stays empty; a note would repeat it.
            progress.Report(0);
            await action(cancellation).ConfigureAwait(false);
            progress.Report(1);
        });

    /// <summary>The out-of-process path: builds the standalone runtime and launches it in its own window.</summary>
    static void ToggleStandalone(IServiceProvider services)
    {
        var build = services.GetRequiredService<BuildManager>();
        if (build.IsPlaying)
        {
            build.StopPlay();
            return;
        }

        if (!SaveBefore(services, "build and run"))
        {
            return;
        }

        // A device platform runs the game on the device: export, install and start it there.
        if (build.ActiveProfileDeploys)
        {
            RunExport(services.GetRequiredService<BackgroundTaskRunner>(),
                (token, step) => build.ExportAsync(install: true, cancellationToken: token, step: step));
            return;
        }

        services.GetRequiredService<BackgroundTaskRunner>().Run(
            new BackgroundTaskSpec
            {
                Label = L("Build & run"),
                Kind = BackgroundTaskKind.Build,
                Locks = EditorLocks.Project,
                BlocksUi = true,
                Policy = DuplicatePolicy.Drop,
            },
            async (progress, _) =>
            {
                progress.Report(0, L("Building the standalone runtime"));
                await build.PlayAsync().ConfigureAwait(false);
                progress.Report(1, L("Standalone launched"));
            });
    }
}
