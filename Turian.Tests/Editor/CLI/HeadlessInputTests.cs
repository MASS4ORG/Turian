using Turian.Editor.CLI;

namespace Turian.Tests;

/// <summary>Checks <c>playmode --input</c> and <c>--safe-area</c> without a render device.</summary>
[Collection(SerialTests.Name)]
public sealed class HeadlessInputTests : IDisposable
{
    [TypeId("2c0e3b6a-8d0f-4a7e-9a51-0f6d9b1c7a44")]
    sealed class ProbeComponent : Component
    {
        /// <summary>What the session's first update saw, and every edge after it.</summary>
        public static List<string> Seen { get; } = [];

        [InjectService, JsonIgnore]
        public IInputSource? Input { get; private set; }

        [InjectService, JsonIgnore]
        public SafeAreaService? SafeArea { get; private set; }

        int frame;

        public override void OnUpdate(float deltaTime)
        {
            if (++frame == 1)
            {
                Seen.Add($"screen {SafeArea!.ScreenSize.X}x{SafeArea.ScreenSize.Y} left {SafeArea.Insets.Left}");
            }

            foreach (var touch in Input!.Touches.Where(static t => t.Phase is Engine.Core.TouchPhase.Began or Engine.Core.TouchPhase.Ended))
            {
                Seen.Add($"{frame} {touch.Phase} {touch.Position.X},{touch.Position.Y}");
            }

            if (Input.WasMouseButtonReleased(SilkMouseButton.Left))
            {
                Seen.Add($"{frame} click");
            }

            if (Input.WasKeyPressed(Key.Escape))
            {
                Seen.Add($"{frame} Escape");
            }
        }
    }

    readonly string directory = Directory.CreateTempSubdirectory("turian-headless-input-").FullName;

    /// <summary>Text events preserve Unicode, event order, and the last frame.</summary>
    [Fact]
    public void Parse_PlaysUnicodeTextOnce()
    {
        var script = InputScript.Parse("""[{"frame":2,"text":"é"},{"frame":2,"text":"😀"}]""", 2);
        var input = new BufferedInputSource();
        script.Apply(1, input);
        Assert.Empty(input.TypedText);
        input.NewFrame();
        script.Apply(2, input);
        Assert.Equal("é😀", input.TypedText);
        input.NewFrame();
        Assert.Empty(input.TypedText);
    }

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(directory, recursive: true);

    /// <summary>The session gets the screen, the insets and the scripted events on their frames.</summary>
    [Fact]
    public void Run_ReportsScreenAndPlaysScript()
    {
        var assets = Directory.CreateDirectory(Path.Combine(directory, "Assets")).FullName;
        var sceneFile = Path.Combine(assets, "scene.prefab");
        var root = new Node();
        root.AddComponent(new ProbeComponent());
        Serializer.Save(sceneFile, root);
        var asset = new Prefab { RelativePath = sceneFile };
        var database = new AssetDatabase();
        Assert.True(database.RegisterAsset(asset));
        database.SaveCatalog(directory);
        var settings = new BuildAppSettings { ProjectAbsoluteDir = directory, Title = "Headless input" };
        using var project = HeadlessProject.Open(settings, NullLogger.Instance, withGraphics: false, allowMissingServices: true);
        ProbeComponent.Seen.Clear();
        var script = InputScript.Parse("""
            [{"frame":2,"tap":[5,6]},{"frame":5,"key":"escape"}]
            """, 6);

        var ok = HeadlessPlay.Run(project, project.LoadScene(asset.Id.ToString()), 6, null,
            new ScreenshotOptions { Width = 1080, Height = 2400, Frames = 6, Yaw = 0, Pitch = 0, Headlight = 0 }, default, null, NullLogger.Instance,
            safeArea: new SafeAreaInsets(7, 0, 0, 0), input: script);

        Assert.True(ok);
        Assert.Equal(["screen 1080x2400 left 7", "2 Began 5,6", "3 Ended 5,6", "3 click", "5 Escape"],
            ProbeComponent.Seen);
    }

    /// <summary>A drag moves evenly to its end and lifts; raw touches keep their own ids, so two can pinch.</summary>
    [Fact]
    public void Parse_PlaysDragAndRawTouches()
    {
        var script = InputScript.Parse("""
            [{"frame":1,"drag":[[0,0],[10,0]],"frames":3},
             {"frame":1,"touch":"down","id":7,"at":[1,1]},
             {"frame":2,"touch":"move","id":7,"at":[2,2]},
             {"frame":3,"touch":"up","id":7}]
            """, 10);
        var input = new BufferedInputSource();
        var positions = new List<string>();

        for (var frame = 1; frame <= 5; frame++)
        {
            script.Apply(frame, input);
            positions.Add(string.Join(' ', input.Touches.OrderBy(static t => t.Id)
                .Select(static t => $"{t.Id}:{t.Position.X}{(t.Phase == Engine.Core.TouchPhase.Ended ? "!" : "")}")));
            input.NewFrame();
        }

        Assert.Equal(["-1:0 7:1", "-1:5 7:2", "-1:10 7:2!", "-1:10!", ""], positions);
    }

    /// <summary>A bad script fails before play, naming the entry and what is wrong with it.</summary>
    [Theory]
    [InlineData("nope", "not valid JSON")]
    [InlineData("{}", "JSON array")]
    [InlineData("""[{"frame":1,"tap":[1,2],"key":"A"}]""", "exactly one of")]
    [InlineData("""[{"frame":1,"tap":[1,2],"hold":2}]""", "unknown field 'hold'")]
    [InlineData("""[{"tap":[1,2]}]""", "'frame' must be")]
    [InlineData("""[{"frame":11,"tap":[1,2]}]""", "'frame' must be")]
    [InlineData("""[{"frame":10,"tap":[1,2]}]""", "past --frames 10")]
    [InlineData("""[{"frame":1,"tap":[1]}]""", "[x,y]")]
    [InlineData("""[{"frame":1,"tap":["a",1]}]""", "entry 1")]
    [InlineData("""[{"frame":1,"drag":[[1,2]],"frames":2}]""", "two positions")]
    [InlineData("""[{"frame":1,"key":"Nope"}]""", "unknown key")]
    [InlineData("""[{"frame":1,"touch":"press","id":1,"at":[1,2]}]""", "down, move or up")]
    [InlineData("""[{"frame":1,"touch":"down","id":1}]""", "needs 'at'")]
    [InlineData("""[1]""", "entry 1")]
    public void Parse_RejectsBadScripts(string json, string problem)
    {
        var error = Assert.Throws<InvalidDataException>(() => InputScript.Parse(json, 10));

        Assert.Contains(problem, error.Message, StringComparison.Ordinal);
    }

    /// <summary>The command fails with exit code 1 on a bad script or safe area, before touching the project.</summary>
    [Theory]
    [InlineData("--safe-area", "1,2,3")]
    [InlineData("--input", "missing.json")]
    public async Task Playmode_RejectsBadArgumentsBeforePlay(string option, string value)
    {
        var project = await new ProjectBootstrapper().CreateAsync(Path.Combine(directory, "game"));

        var (exitCode, output) = await PrecastBrickFixture.RunCli(directory, "playmode", project!, option, value);

        Assert.Equal(1, exitCode);
        Assert.Contains(value, output, StringComparison.Ordinal);
    }
}
