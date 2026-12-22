using Gaya.App;

// A leading path is what to open, not an option: the headless modes below are recognized after it.
var options = LaunchArguments.Split(args, out _);

if (!LogLevelOption.TryRead(args, out var minimumLevel, out var optionError))
{
    Console.Error.WriteLine(optionError);
    return 2;
}

using var loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(minimumLevel).AddConsole());
var logger = loggerFactory.CreateLogger("Gaya");

// The shell plugin is compiled in; every other plugin comes from the bricks installed for the application.
var bricks = PackagedPlugins.Workspace(PackagedPlugins.DefaultHosts);
var installed = PackagedPlugins.Load(bricks, logger);
var shell = new ShellHost();
var dispatcher = new CommandDispatcher();
var panelAccessor = new PanelAccessor();
using var app = PluginHost.Load([typeof(GayaShellPlugin).Assembly, .. installed.Assemblies], logger,
    services =>
    {
        services.AddSingleton<IShellHost>(shell);
        services.AddSingleton<ICommandDispatcher>(dispatcher);
        services.AddSingleton<IPanelAccessor>(panelAccessor);
        services.AddSingleton(bricks);
    },
    args);
using var workbench = new Workbench(app);
dispatcher.Bind(workbench);
panelAccessor.Bind(workbench);
shell.PanelRequested += workbench.ShowPanel;
shell.CommandPaletteRequested += workbench.ToggleCommandPalette;

// Headless: `--dump <file.png> [WxH]` renders one workbench frame and exits (CI / visual review).
if (options is ["--dump", _, ..])
{
    var (width, height) = options.Length >= 3 && options[2].Split('x') is [var ws, var hs]
        && int.TryParse(ws, out var parsedWidth) && int.TryParse(hs, out var parsedHeight)
        ? (parsedWidth, parsedHeight)
        : (1600, 950);

    DumpFrame(workbench, options[1], width, height, logger);
    return 0;
}

// Headless: `--script <file.json>` drives the workbench through injected input (Guinevere.InputScript).
if (options is ["--script", _, ..])
{
    var script = InputScript.FromJson(File.ReadAllText(options[1]));
    if (script is null)
    {
        logger.LogError("Could not read the input script at {Path}", options[1]);
        return 2;
    }

    var scriptInput = new ScriptedInputHandler();
    var player = new InputScriptPlayer(scriptInput, message => logger.LogInformation("{Message}", message),
        Path.GetDirectoryName(Path.GetFullPath(options[1])));
    var scriptGui = new Gui { Input = scriptInput };
    var textFont = WindowFont("Guinevere.font.ttf");
    scriptGui.ConfigureFonts(textFont, WindowFont("Guinevere.icons.ttf"), WindowFont("Guinevere.widget-icons.ttf"));
    return player.Play(script, scriptGui, workbench.Render, textFont) ? 0 : 1;
}

logger.LogInformation("Gaya starting");

// The workbench installs the theme's style sheets into the Gui every frame they change.
var gui = new Gui();
WindowPlatform.Configure(OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable,
    Environment.SetEnvironmentVariable);
var window = new GuiWindow(gui, 1600, 950, "Gaya");
var pacing = window.Pacing;
pacing.OnDemand = workbench.FrameRate.RenderOnDemand;
var frameRequests = new FrameRequests(gui.RequestFrame, app.Services);

// Closing the window asks about unsaved work through the Exit command, which closes the window again once answered.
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
    if (exitApproved || !dispatcher.CanExecute(GayaShellPlugin.ExitCommand))
    {
        return true;
    }

    dispatcher.Execute(GayaShellPlugin.ExitCommand);
    return exitApproved;
};

// The window and the requests are disposed only after RunGui returns, so the frame callback never sees them disposed.
try
{
    shell.ExitRequested += ApproveExit;
    window.RunGui(() =>
    {
        pacing.OnDemand = workbench.FrameRate.RenderOnDemand;
        if (gui.Pass == Pass.Pass1Build)
        {
            workbench.FrameRate.Wait();
        }

        workbench.Render(gui);
    });
}
finally
{
    shell.ExitRequested -= ApproveExit;
    frameRequests.Dispose();
    window.Dispose();
}

logger.LogInformation("Gaya exited");
return 0;

static void DumpFrame(Workbench workbench, string path, int width, int height, ILogger logger)
{
    var gui = new Gui { Input = new HeadlessInput() };
    gui.ConfigureFonts(WindowFont("Guinevere.font.ttf"), WindowFont("Guinevere.icons.ttf"),
        WindowFont("Guinevere.widget-icons.ttf"));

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

    using var image = surface.Snapshot();
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    using var file = File.Create(path);
    data.SaveTo(file);
    logger.LogInformation("Wrote workbench frame {Width}x{Height} to {Path}", width, height, path);
}

// The fonts the real window embeds, so headless frames draw the same glyphs as the running application.
static Font WindowFont(string resource) =>
    Font.FromStream(typeof(GuiWindow).Assembly.GetManifestResourceStream(resource)
        ?? throw new InvalidOperationException($"Missing font resource {resource}"));
