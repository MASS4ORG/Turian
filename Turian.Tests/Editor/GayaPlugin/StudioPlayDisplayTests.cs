using TouchPhase = Turian.Engine.Core.TouchPhase;

namespace Turian.Tests;

/// <summary>Release gate: the worker presents frames at the displayed size and receives emulated touches, not the mouse.</summary>
[Collection(SerialTests.Name)]
[Trait("Category", "E2E")]
public sealed class StudioPlayDisplayTests(VulkanFixture vulkan) : IClassFixture<VulkanFixture>
{
    const string TouchProbeSource = """
        using System.Text.Json.Serialization;
        namespace Usercode;
        public sealed class TouchProbe : Component
        {
            [InjectService, JsonIgnore]
            public IInputSource? Input { get; private set; }

            public int Began { get; private set; }
            public int Moved { get; private set; }
            public int Ended { get; private set; }
            public int MousePresses { get; private set; }
            public float LastX { get; private set; }
            public float LastY { get; private set; }

            public override void OnUpdate(float deltaTime)
            {
                if (Input is null)
                {
                    return;
                }

                foreach (var touch in Input.Touches)
                {
                    if (touch.Phase == TouchPhase.Began) { Began++; }
                    else if (touch.Phase == TouchPhase.Moved) { Moved++; }
                    else if (touch.Phase == TouchPhase.Ended) { Ended++; }
                    LastX = touch.Position.X;
                    LastY = touch.Position.Y;
                }

                if (Input.WasMouseButtonPressed(MouseButton.Left))
                {
                    MousePresses++;
                }
            }
        }
        """;

    /// <summary>After PresentSizeAsync, frames arrive at the display size: fewer bytes than the render size.</summary>
    [Fact]
    public async Task PresentSizeScalesTheStreamedFrames()
    {
        await Run("present", static async (session, project, token) =>
        {
            await session.StartFromEditorAsync(StudioPlayE2E.LoadSettings(project), StudioPlayE2E.SceneJson("Present"),
                "play-e2e", width: 400, height: 800, cancellationToken: token);
            var first = await StudioPlayE2E.WaitForFrameAsync(session, token);
            await session.PresentSizeAsync(100, 200);
            StudioPlayFrame frame;
            do
            {
                frame = await StudioPlayE2E.WaitForFrameAsync(session, token);
            }
            while (frame.Width != 100);

            TestContext.Current.SendDiagnosticMessage("Frame bytes: render {0}x{1} = {2}, presented {3}x{4} = {5}",
                first.Width, first.Height, first.Pixels.Length, frame.Width, frame.Height, frame.Pixels.Length);
            Assert.Equal((100u, 200u), (frame.Width, frame.Height));
            Assert.Equal(100 * 200 * 4, frame.Pixels.Length);
            Assert.Equal((400u, 800u), (first.Width, first.Height));
        });
    }

    /// <summary>A touch sequence reaches IInputSource.Touches as began, moved and ended; the only mouse press is the finger's.</summary>
    [Fact]
    public async Task TouchControlsReachTheGameAsTouchesNotMouse()
    {
        await Run("touch", static async (session, project, token) =>
        {
            var probe = Guid.NewGuid();
            StudioPlayE2E.WriteScript(project, "TouchProbe.cs", probe, TouchProbeSource);
            await StudioPlayE2E.StartAsync(session, project, StudioPlayE2E.SceneJson("Touch", probe), token);
            await StudioPlayE2E.WaitForFrameAsync(session, token);

            await session.SendTouchAsync(TouchPhase.Began, 1, new Vector2(10f, 20f));
            await Task.Delay(150, token);
            await session.SendTouchAsync(TouchPhase.Moved, 1, new Vector2(30f, 40f));
            await Task.Delay(150, token);
            await session.SendTouchAsync(TouchPhase.Ended, 1, default);

            JsonObject scene;
            do
            {
                await Task.Delay(100, token);
                scene = await StudioPlayE2E.RunningSceneAsync(session, token);
            }
            while (StudioPlayE2E.Member(scene, "Ended", 0) < 1);

            // The engine's first finger drives the mouse itself (TouchEmulatesMouse), so exactly one press is the
            // finger's own; a second would mean the Studio had sent a real mouse button as well.
            Assert.Equal((1, 1, 1, 1), (StudioPlayE2E.Member(scene, "Began", 0), StudioPlayE2E.Member(scene, "Moved", 0),
                StudioPlayE2E.Member(scene, "Ended", 0), StudioPlayE2E.Member(scene, "MousePresses", 0)));
            Assert.Equal((30f, 40f), (StudioPlayE2E.Member(scene, "LastX", 0f), StudioPlayE2E.Member(scene, "LastY", 0f)));
        });
    }

    async Task Run(string name, Func<StudioPlayProcessSession, string, CancellationToken, Task> body)
    {
        if (!vulkan.Available)
        {
            Assert.Skip(vulkan.SkipReason);
        }

        var appHost = StudioPlayE2E.AppHost();
        var root = Path.Combine(Path.GetTempPath(), $"turian-play-{name}-{Guid.NewGuid():N}");
        LogBuffer.Clear();
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            await using var session =
                new StudioPlayProcessSession(appHost, LogBuffer.Provider.CreateLogger("Project.Play"));
            await body(session, project, timeout.Token);
            await session.StopAsync();
        }
        finally
        {
            LogBuffer.Clear();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
