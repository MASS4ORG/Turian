// Builds libghostty-vt for every platform the terminal brick ships.
//
// Usage (needs Zig 0.17 and a Ghostty checkout at the pinned commit):
//   dotnet run tools/ghostty-native.cs -- <ghostty checkout> [rid ...]

using System.Diagnostics;

const string Commit = "3b9972e41e7644502d808d324c3ba61697d490cd";

// The glibc version keeps the Linux libraries loadable on every distribution .NET itself supports.
(string Rid, string Target, string Built, string Shipped)[] targets =
[
    ("linux-x64", "x86_64-linux-gnu.2.27", "lib/libghostty-vt.so", "libghostty-vt.so"),
    ("linux-arm64", "aarch64-linux-gnu.2.27", "lib/libghostty-vt.so", "libghostty-vt.so"),
    ("win-x64", "x86_64-windows-gnu", "bin/ghostty-vt.dll", "ghostty-vt.dll"),
    ("win-arm64", "aarch64-windows-gnu", "bin/ghostty-vt.dll", "ghostty-vt.dll"),
    ("osx-x64", "x86_64-macos", "lib/libghostty-vt.dylib", "libghostty-vt.dylib"),
    ("osx-arm64", "aarch64-macos", "lib/libghostty-vt.dylib", "libghostty-vt.dylib"),
];

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: dotnet run tools/ghostty-native.cs -- <ghostty checkout> [rid ...]");
    return 1;
}

var ghostty = Path.GetFullPath(args[0]);
var native = Path.Combine(Path.GetDirectoryName(ScriptPath())!, "..", "Gaya", "Packages", "org.mass4.gaya.terminal",
    "Brick~", "Native");
if (Run("git", ghostty, "rev-parse", "HEAD") is var (_, head) && head.Trim() != Commit)
{
    Console.Error.WriteLine($"The checkout is at {head.Trim()}, not at {Commit}. Check it out, or change the pin here.");
    return 1;
}

var failed = false;
var chosen = targets.Where(target => args.Length == 1 || args.Skip(1).Contains(target.Rid));
foreach (var (rid, target, built, shipped) in chosen)
{
    var prefix = Path.Combine(ghostty, "zig-out", rid);
    var (code, output) = Run("zig", ghostty, "build", "-Demit-lib-vt", "-Doptimize=ReleaseFast", "-Dstrip=true",
        $"-Dtarget={target}", "--prefix", prefix, "--summary", "none");
    if (code != 0)
    {
        Console.Error.WriteLine($"{rid}: failed{Environment.NewLine}{output}");
        failed = true;
        continue;
    }

    var destination = Path.Combine(native, rid);
    Directory.CreateDirectory(destination);
    File.Copy(Path.Combine(prefix, built), Path.Combine(destination, shipped), overwrite: true);
    Console.WriteLine($"{rid}: {new FileInfo(Path.Combine(destination, shipped)).Length / 1024} KB");
}

File.Copy(Path.Combine(ghostty, "LICENSE"), Path.Combine(native, "LICENSE-ghostty.txt"), overwrite: true);
return failed ? 1 : 0;

static (int Code, string Output) Run(string file, string folder, params string[] arguments)
{
    var start = new ProcessStartInfo(file, arguments)
    {
        WorkingDirectory = folder,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    using var process = Process.Start(start)!;
    var errors = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output + errors.Result);
}

static string ScriptPath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
