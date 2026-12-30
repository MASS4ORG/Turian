// The guard's own flags come off first, so no later parsing sees them.
args = StudioGuard.Strip(args, out var guarded, out var recoveredFile);

// A Play worker reuses the CLI's existing worker command while running under the Studio apphost.
if (args.Length > 0 && args[0] == "--play-worker")
{
    return await Turian.Editor.CLI.Program.Main(["playworker", .. args[1..]]);
}

// The load check that runs a compiled script in a helper process before Studio loads it.
if (args.Length > 0 && args[0] == "--probe-code")
{
    return await Turian.Editor.CLI.Program.Main(["probecode", .. args[1..]]);
}

// A leading path is what to open, not an option: the headless modes below are recognized after it.
var options = LaunchArguments.Split(args, out _);

// An interactive run becomes the guard, which runs this same program again as its child.
if (StudioGuard.ShouldGuard(options, guarded))
{
    return StudioGuard.Run(args);
}

LogLevel minimumLevel;
try { minimumLevel = StudioLogOptions.MinimumLevel(args); }
catch (ArgumentException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}
using var loggerFactory = LoggerFactory.Create(builder => builder
    .SetMinimumLevel(minimumLevel)
    .AddConsole()
    .AddProvider(LogBuffer.Provider));
Log.Configure(loggerFactory);
if (recoveredFile is not null)
{
    StudioGuard.ReportRecovered(recoveredFile, Log.Logger);
}

// Before any MSBuild type loads, and before a scene deserializes: user components would otherwise
// come back as MissingComponent.
BuildManager.MsBuildLocatorRegisterDefaults();

// Built-in plugins are compiled in; the rest come from the studio packages the user installed.
var insightsAssembly = typeof(Turian.BuildInsights.Studio.BuildInsightsPlugin).Assembly;
var studioBricks = TurianStudioBricks.Workspace();
var studioPackages = PackagedPlugins.Load(studioBricks, Log.Logger);
// Game bricks loaded for the studio are discoverable in a project only while that project enables them.
BrickAssemblies.RecordGameBricks(studioPackages.Packages);
var pluginAssemblies = new[] { typeof(GayaPlugin).Assembly, insightsAssembly }
    .Concat(studioPackages.Assemblies.Where(assembly => assembly.GetName().Name != insightsAssembly.GetName().Name));
var shell = new ShellHost();
var dispatcher = new CommandDispatcher();
var panelAccessor = new PanelAccessor();
using var app = PluginHost.Load(pluginAssemblies, Log.Logger,
    services =>
    {
        services.AddSingleton(new ApplicationContext(ApplicationKind.Editor,
            Interactive: options is not ["--dump" or "--script", ..]));
        services.AddSingleton<IShellHost>(shell);
        services.AddSingleton<ICommandDispatcher>(dispatcher);
        services.AddSingleton<IPanelAccessor>(panelAccessor);
        services.AddSingleton(studioBricks);
        if (recoveredFile is not null)
        {
            services.AddSingleton(new RecoveredStart());
        }
    },
    args, previousAppearancePageId: "gaya.turian.appearance");
using var workbench = new Workbench(app);
dispatcher.Bind(workbench);
panelAccessor.Bind(workbench);
shell.PanelRequested += workbench.ShowPanel;
shell.CommandPaletteRequested += workbench.ToggleCommandPalette;

// Headless: `--dump <file.png> [WxH]` renders one workbench frame and exits (CI / visual review).
if (options is ["--dump", _, ..])
{
    var (w, h) = options.Length >= 3 && options[2].Split('x') is [var ws, var hs]
        && int.TryParse(ws, out var pw) && int.TryParse(hs, out var ph)
        ? (pw, ph)
        : (1600, 950);

    DumpFrame(workbench, options[1], w, h, app.Services.GetRequiredService<IShellLocalization>());
    return 0;
}

// Headless: `--script <file.json>` drives the workbench through injected input (Guinevere.InputScript).
if (options is ["--script", _, ..])
{
    var script = InputScript.FromJson(File.ReadAllText(options[1]));
    if (script is null)
    {
        Log.Logger.LogError("Could not read the input script at {Path}", options[1]);
        return 2;
    }

    var scriptInput = new ScriptedInputHandler();
    var player = new InputScriptPlayer(scriptInput, message => Log.Logger.LogInformation("{Message}", message),
        Path.GetDirectoryName(Path.GetFullPath(options[1])));
    var scriptGui = new Gui { Input = scriptInput };
    var textFont = WindowFont("Guinevere.font.ttf");
    scriptGui.ConfigureFonts(textFont, WindowFont("Guinevere.icons.ttf"), WindowFont("Guinevere.widget-icons.ttf"));
    using var scriptFonts = new StudioFonts(scriptGui);
    if (!scriptFonts.TryAddBuiltinCjk(out var scriptFontProblem))
    {
        Log.Logger.LogError("The built-in CJK font pack could not be loaded: {Problem}", scriptFontProblem);
    }

    scriptFonts.FollowLocalization(app.Services.GetRequiredService<IShellLocalization>());
    var passed = player.Play(script, scriptGui, workbench.Render, textFont);
    return passed ? 0 : 1;
}

Log.Logger.LogInformation("Gaya starting");

// The workbench installs the theme's style sheets into the Gui every frame they change.
var gui = new Gui();
WindowPlatform.Configure(OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable,
    Environment.SetEnvironmentVariable);
var window = new GuiWindow(gui, 1600, 950, "Gaya");
// The window embeds the Latin faces; the built-in CJK font-pack brick supplies the selected regional fallback.
using var studioFonts = new StudioFonts(gui);
if (!studioFonts.TryAddBuiltinCjk(out var fontProblem))
{
    Log.Logger.LogError("The built-in CJK font pack could not be loaded: {Problem}", fontProblem);
}

studioFonts.FollowLocalization(app.Services.GetRequiredService<IShellLocalization>());
var pacing = window.Pacing;
pacing.OnDemand = workbench.FrameRate.RenderOnDemand;
var frameRequests = new FrameRequestBridge(gui, app.Services);
var activeWorkbench = workbench;

// Closing the window asks about unsaved work through the Exit command, which closes the window again once answered.
const string exitCommand = "gaya.turian.exit";
var exitApproved = false;
void ApproveExit()
{
    exitApproved = true;
    // ApproveExit is unsubscribed before the window is disposed.
    // ReSharper disable once AccessToDisposedClosure
    window.Close();
}

window.CloseRequested = () =>
{
    if (exitApproved || !dispatcher.CanExecute(exitCommand))
    {
        return true;
    }

    dispatcher.Execute(exitCommand);
    return exitApproved;
};

// The window and the bridge are disposed only after RunGui returns, so the frame callback never sees them disposed.
try
{
    shell.ExitRequested += ApproveExit;
    window.RunGui(() =>
    {
        pacing.OnDemand = activeWorkbench.FrameRate.RenderOnDemand;
        if (gui.Pass == Pass.Pass1Build)
        {
            activeWorkbench.FrameRate.Wait();
        }

        activeWorkbench.Render(gui);
    });
}
finally
{
    shell.ExitRequested -= ApproveExit;
    frameRequests.Dispose(); // Unhooks service events before the window goes away.
    window.Dispose();
}

Log.Logger.LogInformation("Studio exited");
return 0;

static void DumpFrame(Workbench workbench, string path, int width, int height, IShellLocalization shell)
{
    var gui = new Gui { Input = new HeadlessInput() };
    gui.ConfigureFonts(WindowFont("Guinevere.font.ttf"), WindowFont("Guinevere.icons.ttf"),
        WindowFont("Guinevere.widget-icons.ttf"));
    using var studioFonts = new StudioFonts(gui);
    if (!studioFonts.TryAddBuiltinCjk(out var fontProblem))
    {
        Log.Logger.LogError("The built-in CJK font pack could not be loaded: {Problem}", fontProblem);
    }

    studioFonts.FollowLocalization(shell);

    using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
    var canvas = surface.Canvas;
    canvas.Clear(SKColors.Black);

    gui.SetStage(Pass.Pass1Build);
    gui.BeginFrame(canvas);
    workbench.Render(gui);
    gui.CalculateLayout();
    gui.SetStage(Pass.Pass2Render);
    workbench.Render(gui);
    gui.Render();
    gui.EndFrame();
    canvas.Flush();

    if (Environment.GetEnvironmentVariable("GV_TREE") is not null)
    {
        DumpTree(gui.RootNode!, 0);
    }

    using var image = surface.Snapshot();
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    using var file = File.Create(path);
    data.SaveTo(file);
    Log.Logger.LogInformation("Wrote workbench frame {Width}x{Height} to {Path}", width, height, path);
}

// The fonts the real window embeds, so headless frames draw the same glyphs as the running studio.
static Font WindowFont(string resource) =>
    Font.FromStream(typeof(GuiWindow).Assembly.GetManifestResourceStream(resource)
        ?? throw new InvalidOperationException($"Missing font resource {resource}"));

static void DumpTree(LayoutNode n, int depth)
{
    var r = n.Rect;
    var id = n.Id.Length > 60 ? "…" + n.Id[^58..] : n.Id;
    Console.Error.WriteLine($"{new string(' ', depth * 2)}[{r.X:0},{r.Y:0} {r.W:0}x{r.H:0}] kids={n.Children.Count} {id}");
    foreach (var c in n.Children)
    {
        DumpTree(c, depth + 1);
    }
}
