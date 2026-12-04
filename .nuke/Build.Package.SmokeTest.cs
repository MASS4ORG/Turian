using System.Runtime.InteropServices;

namespace Build;

sealed partial class Build
{
    /// <summary>Runs the packaged launchers from freshly extracted Release artifacts.</summary>
    public Target PackageSmokeTest => td => td
        .Requires(() => Config == ConfigurationOptions.Release)
        .Requires(() => RuntimeIdentifier == RuntimeInformation.RuntimeIdentifier)
        .DependsOn(Pack, DebianPackage)
        .Executes(() =>
        {
            var extracted = (AbsolutePath)Directory.CreateTempSubdirectory("turian-package-test-").FullName;
            try
            {
                var zipDirectory = extracted / "zip";
                ZipFile.ExtractToDirectory(PackedArchive, zipDirectory);
                SmokeTestLaunchers(zipDirectory);

                if (DebianArchitectures.ContainsKey(RuntimeIdentifier))
                {
                    var debDirectory = extracted / "deb";
                    foreach (var package in new[] { "turian-common", CliLauncherName, StudioLauncherName })
                    {
                        ProcessTasks.StartProcess("dpkg-deb", $"-x \"{DebianArchive(package)}\" \"{debDirectory}\"")
                            .AssertZeroExitCode();
                    }

                    SmokeTestLaunchers(debDirectory / "usr" / "lib" / "turian");
                }
            }
            finally
            {
                extracted.DeleteDirectory();
            }
        });

    void SmokeTestLaunchers(AbsolutePath applicationDirectory)
    {
        var workingDirectory = (AbsolutePath)Directory.CreateTempSubdirectory("turian-launch-test-").FullName;
        try
        {
            RunPackagedLauncher(applicationDirectory, workingDirectory, CliLauncherName, "--help");
            SmokeTestStudio(applicationDirectory, workingDirectory);

            var settings = workingDirectory / "config" / "studio" / "Bricks";
            settings.CreateDirectory();
            var manifest = settings / "manifest.json";
            manifest.WriteAllText("""{"dependencies":{"org.example.missing":"file:../missing-dependency"}}""");
            SmokeTestStudio(applicationDirectory, workingDirectory);

            manifest.WriteAllText("{}");
            var links = settings / "links.json";
            links.WriteAllText("""{"links":{"org.example.missing":"../missing-link"}}""");
            SmokeTestStudio(applicationDirectory, workingDirectory);

            links.DeleteFile();
            manifest.WriteAllText("""{"dependencies":null}""");
            SmokeTestStudio(applicationDirectory, workingDirectory);
        }
        finally
        {
            workingDirectory.DeleteDirectory();
        }
    }

    void SmokeTestStudio(AbsolutePath applicationDirectory, AbsolutePath workingDirectory)
    {
        var frame = workingDirectory / "studio.png";
        frame.DeleteFile();
        RunPackagedLauncher(applicationDirectory, workingDirectory, StudioLauncherName, "--dump", frame, "800x600");
        if (!File.Exists(frame) || new FileInfo(frame).Length == 0)
        {
            throw new InvalidOperationException($"Studio from {applicationDirectory} did not render a frame.");
        }
    }

    static void RunPackagedLauncher(AbsolutePath applicationDirectory, AbsolutePath workingDirectory,
        string name, params string[] args)
    {
        var launcher = applicationDirectory / (OperatingSystem.IsWindows() ? $"{name}.exe" : name);
        Log.Information("Smoke testing {Launcher} {Arguments}", launcher, string.Join(' ', args));
        var start = new ProcessStartInfo(launcher) { WorkingDirectory = workingDirectory };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["GAYA_CONFIG_HOME"] = workingDirectory / "config";
        start.Environment["GAYA_BRICKS"] = workingDirectory / "bricks";
        var runtimeDirectory = (AbsolutePath)Path.GetDirectoryName(typeof(object).Assembly.Location);
        var dotnetRoot = runtimeDirectory.Parent?.Parent?.Parent
                         ?? throw new InvalidOperationException($"{runtimeDirectory} has no dotnet root above it.");
        start.Environment.TryAdd("DOTNET_ROOT", dotnetRoot);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {launcher}.");
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException($"{launcher} did not exit within 60 seconds.");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{launcher} failed with exit code {process.ExitCode}.");
        }
    }
}
