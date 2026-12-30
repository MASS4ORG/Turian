using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Turian.Editor.Bootstrap;

var lib = Path.Combine(AppContext.BaseDirectory, "lib");
if (File.Exists(Path.Combine(AppContext.BaseDirectory, "current")))
{
    var version = InstallPointer.Read(AppContext.BaseDirectory);
    var launcher = Path.Combine(AppContext.BaseDirectory, version, Path.GetFileName(Environment.ProcessPath)!);
    if (!OperatingSystem.IsWindows())
    {
        UnixLauncher.Replace(launcher, args);
    }

    var start = new ProcessStartInfo(launcher);
    foreach (var argument in args)
    {
        start.ArgumentList.Add(argument);
    }

    using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {launcher}.");
    await process.WaitForExitAsync();
    return process.ExitCode;
}

AssemblyLoadContext.Default.Resolving += (_, name) => TryLoad(name.Name);
var entry = Path.GetFileNameWithoutExtension(Environment.ProcessPath) switch
{
    "turian-cli" => "Turian.Editor.CLI",
    "turian-studio" => "Turian.Editor.Studio",
    _ => throw new InvalidOperationException("Unknown Turian launcher.")
};
var result = (TryLoad(entry) ?? throw new FileNotFoundException($"Could not load {entry} from {lib}."))
    .EntryPoint?.Invoke(null, [args]);
return result switch { Task<int> task => await task, Task task => await Await(task), int code => code, _ => 0 };

Assembly? TryLoad(string? name)
{
    var path = Path.Combine(lib, $"{name}.dll");
    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
}

static async Task<int> Await(Task task) { await task; return 0; }
