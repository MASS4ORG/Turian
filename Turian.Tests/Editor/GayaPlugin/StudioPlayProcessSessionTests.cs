using System.IO.Pipes;
using Turian.Editor.Core.Play;

namespace Turian.Tests;

/// <summary>Exercises packaged Studio self-relaunch for a real isolated Play worker.</summary>
[Collection(SerialTests.Name)]
[Trait("Category", "E2E")]
public sealed class StudioPlayProcessSessionTests(VulkanFixture vulkan)
    : IClassFixture<VulkanFixture>
{
    /// <summary>A long temporary folder moves the pipe's socket to a short path that still connects.</summary>
    [Fact]
    public async Task ALongTemporaryFolderStillGivesAPipeThatConnects()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Named pipes have no socket path on Windows.");
        }

        var name = $"turian-test-{Guid.NewGuid():N}";
        Assert.Equal(name, StudioPlayProcessSession.PipeName(name, "/tmp"));
        var pipeName = StudioPlayProcessSession.PipeName(name, "/tmp/" + new string('x', 80));
        Assert.Equal("/tmp/" + name, pipeName);

        var cancel = TestContext.Current.CancellationToken;
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(cancel), client.ConnectAsync(5000, cancel));
        Assert.True(server.IsConnected);
    }

    /// <summary>The Release Studio apphost starts a worker, streams a frame, survives a killed child, and restarts.</summary>
    [Fact]
    public async Task ReleaseStudioAppHostLaunchesAndRestartsPlayWorker()
    {
        if (!vulkan.Available)
        {
            Assert.Skip(vulkan.SkipReason);
        }

        var appHost = typeof(StudioPlayProcessSessionTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(static metadata => metadata.Key == "TurianStudioAppHost").Value;
        Assert.True(File.Exists(appHost), $"Build the Studio apphost in Release before running this test: {appHost}");

        var root = Path.Combine(Path.GetTempPath(), $"turian-studio-play-process-{Guid.NewGuid():N}");
        string? project = null;
        LogBuffer.Clear();
        try
        {
            project = await new ProjectBootstrapper().CreateAsync(Path.Combine(root, "project"));
            Assert.NotNull(project);
            var snapshot = Path.Combine(project, "Assets", "scene-01.prefab");
            await using var session = new StudioPlayProcessSession(appHost,
                LogBuffer.Provider.CreateLogger("Project.Play"));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));

            await session.StartAsync(project, snapshot, 64, 64, timeout.Token);
            Assert.True(session.IsReady);
            await WaitForFrame(session, timeout.Token);

            var child = StudioPlayE2E.WorkerProcess(session);
            child.Kill(entireProcessTree: true);
            await WaitForCrashRecord(timeout.Token);
            var crashRecords = UnexpectedExitRecords();
            Assert.Single(crashRecords);

            var localPackage = Path.Combine(root, "local-package");
            Directory.CreateDirectory(localPackage);
            const string packageId = "user.test.playprocess";
            new PackageManifest { Name = packageId, Version = SemanticVersion.Parse("1.0.0") }.Save(localPackage);
            File.WriteAllText(Path.Combine(localPackage, "snapshot-fixture.txt"), "copied package input");
            var manifest = ProjectManifest.Load(project).Manifest;
            manifest.Dependencies[packageId] = $"file:{Path.GetRelativePath(Path.Combine(project, ProjectManifest.DirectoryName), localPackage).Replace('\\', '/')}";
            manifest.Save(project);
            ProjectPackages.Invalidate(project);

            var sceneRoot = Serializer.Load<Node>(snapshot) ?? throw new InvalidDataException("The test scene could not be loaded.");
            sceneRoot.Name = "Unsaved Play Scene";
            var sceneJson = Serializer.Serialize(sceneRoot);
            var loadedSettings = SettingsService.Load(project)
                ?? throw new InvalidOperationException("The test project settings could not be loaded.");
            ProjectSettingsLoader.LoadFromSources(loadedSettings);
            var settings = new SettingsService();
            settings.Set(loadedSettings);

            await session.StartFromEditorAsync(settings, sceneJson, "play-process-e2e", width: 64, height: 64,
                cancellationToken: timeout.Token);
            Assert.True(session.IsReady);
            await WaitForFrame(session, timeout.Token);
            Assert.Equal("play-process-e2e", session.PlayingDocumentId);

            var workerRoot = StudioPlayE2E.WorkerProcess(session).StartInfo.WorkingDirectory;
            Assert.Equal("play-input", Path.GetFileName(workerRoot));
            Assert.Equal("copied package input", File.ReadAllText(Path.Combine(workerRoot, "Bricks", "PlayPackages",
                packageId, "snapshot-fixture.txt")));
            await StudioPlayE2E.WaitForRootAsync(session, "Unsaved Play Scene", timeout.Token);

            // Studio's edits to the running scene: a rename and a new child, sent as the mirror sends them.
            var running = Serializer.Serialize(await RunningScene(session, timeout.Token));
            var edited = Serializer.LoadData<Node>(running) ?? throw new InvalidDataException("No running scene.");
            edited.Name = "Edited While Playing";
            edited.Children.Add(new Node { Name = "Added While Playing" });
            await session.SyncRuntimeAsync(SceneMirror.Diff(running, Serializer.Serialize(edited)))
                .WaitAsync(timeout.Token);
            var after = await RunningScene(session, timeout.Token);
            Assert.Equal("Edited While Playing", after.Name);
            Assert.Contains(after.Children, child => child.Name == "Added While Playing");

            // The first pose answer holds every node; a still scene then has nothing to say.
            var poses = await session.RequestPosesAsync().WaitAsync(timeout.Token);
            Assert.NotEmpty(poses!);
            Assert.True(PoseStream.IsValid(poses));
            await session.StopAsync();
            Assert.True(Directory.Exists(workerRoot));
            Assert.False(File.Exists(Path.Combine(workerRoot, "scene.asset")));

            Assert.Single(UnexpectedExitRecords());
        }
        catch (Exception error)
        {
            var childOutput = string.Join(Environment.NewLine, LogBuffer.Snapshot().Select(static line => line.Text));
            throw new InvalidOperationException($"Studio worker integration failed. Output:{Environment.NewLine}{childOutput}", error);
        }
        finally
        {
            ProjectPackages.Invalidate(project ?? root);
            LogBuffer.Clear();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    static async Task WaitForFrame(StudioPlayProcessSession session, CancellationToken cancellationToken)
    {
        while (session.TakeLatestFrame() is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(25, cancellationToken);
        }
    }

    static async Task<Node> RunningScene(StudioPlayProcessSession session, CancellationToken cancellationToken) =>
        Serializer.LoadData<Node>((await StudioPlayE2E.RunningSceneAsync(session, cancellationToken))
            .ToJsonString(Serializer.JsonOptions)) ?? throw new InvalidDataException("No running scene.");

    static IReadOnlyList<LogLine> UnexpectedExitRecords() => LogBuffer.Snapshot()
        .Where(static line => line.Category == "Project.Play"
            && line.Text.Contains("Play child exited unexpectedly", StringComparison.Ordinal))
        .ToArray();

    static async Task WaitForCrashRecord(CancellationToken cancellationToken)
    {
        while (UnexpectedExitRecords().Count == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(25, cancellationToken);
        }
    }
}
