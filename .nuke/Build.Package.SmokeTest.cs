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
                var installDirectory = zipDirectory / InstallDirectoryName;
                Check(Directory.EnumerateFileSystemEntries(zipDirectory).SequenceEqual([installDirectory.ToString()]),
                    "The portable archive must contain only the Gaya install root.");
                Check(Directory.EnumerateDirectories(installDirectory).Select(Path.GetFileName).SequenceEqual([Version]),
                    "The portable archive must contain exactly one version directory.");
                SmokeTestInstall(installDirectory, "zip");
                SmokeTestGaya(extracted / "gaya");

                // Launch via the pointer with a Windows line ending too.
                File.WriteAllText(installDirectory / "current", Version + "\r\n");
                RunPackagedLauncher(installDirectory, extracted, CliLauncherName, "--help");
                if (!OperatingSystem.IsWindows())
                {
                    SmokeTestUnixLauncher(installDirectory, extracted / "launcher-test");
                }

                if (DebianArchitectures.ContainsKey(RuntimeIdentifier))
                {
                    var debDirectory = extracted / "deb";
                    foreach (var package in new[] { "turian-common", CliLauncherName, StudioLauncherName })
                    {
                        ProcessTasks.StartProcess("dpkg-deb", $"-x \"{DebianArchive(package)}\" \"{debDirectory}\"")
                            .AssertZeroExitCode();
                    }

                    var controlDirectory = extracted / "control";
                    ProcessTasks.StartProcess("dpkg-deb", $"-e \"{DebianArchive("turian-common")}\" \"{controlDirectory}\"")
                        .AssertZeroExitCode();
                    ProcessTasks.StartProcess("sh", $"\"{controlDirectory / "postinst"}\" configure",
                        environmentVariables: new Dictionary<string, string> { ["DPKG_ROOT"] = debDirectory })
                        .AssertZeroExitCode();
                    SmokeTestInstall(DebianInstallDirectory(debDirectory), "deb");
                }
            }
            finally
            {
                extracted.DeleteDirectory();
            }
        });

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    void SmokeTestUnixLauncher(AbsolutePath packagedDirectory, AbsolutePath testDirectory)
    {
        var versionDirectory = testDirectory / Version;
        versionDirectory.CreateDirectory();
        File.Copy(packagedDirectory / CliLauncherName, testDirectory / CliLauncherName);
        File.WriteAllText(testDirectory / "current", Version);
        var selectedLauncher = versionDirectory / CliLauncherName;
        File.WriteAllText(selectedLauncher, "#!/bin/sh\nprintf '%s\\n' \"$$\" \"$1\"\nexec sleep 30\n");
        File.SetUnixFileMode(selectedLauncher, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        const string argument = "a café with spaces";
        var start = PackagedLauncherStart(testDirectory, testDirectory, CliLauncherName, [argument]);
        start.RedirectStandardOutput = true;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the launcher probe.");
        try
        {
            var timeout = TimeSpan.FromSeconds(10);
            var selectedPid = process.StandardOutput.ReadLineAsync().WaitAsync(timeout).GetAwaiter().GetResult();
            Check(selectedPid == process.Id.ToString(CultureInfo.InvariantCulture),
                "The selected launcher must run under the original launcher PID.");
            var selectedArgument = process.StandardOutput.ReadLineAsync().WaitAsync(timeout).GetAwaiter().GetResult();
            Check(selectedArgument == argument, "The selected launcher did not receive the original argument.");
            ProcessTasks.StartProcess("kill", $"-TERM {process.Id}").AssertZeroExitCode();
            Check(process.WaitForExit(10_000), "The selected launcher did not stop when its PID received SIGTERM.");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
        }
    }

    void SmokeTestInstall(AbsolutePath directory, string method)
    {
        Check(File.ReadAllText(directory / "current") == Version + "\n", "The install pointer must use version plus LF.");
        using var provenance = JsonDocument.Parse(File.ReadAllBytes(directory / "install.json"));
        Check(provenance.RootElement.GetProperty("method").GetString() == method,
            $"The installed provenance must be {method}.");
        Check(Directory.Exists(directory / Version / "lib"), "The installed version directory must contain lib/.");
        SmokeTestLaunchers(directory);
    }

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
        RunToExit(PackagedLauncherStart(applicationDirectory, workingDirectory, name, args));
    }

    static void RunToExit(ProcessStartInfo start)
    {
        var launcher = start.FileName;
        Log.Information("Smoke testing {Launcher} {Arguments}", launcher, string.Join(' ', start.ArgumentList));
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

    static ProcessStartInfo PackagedLauncherStart(AbsolutePath applicationDirectory, AbsolutePath workingDirectory,
        string name, string[] args)
    {
        var launcher = applicationDirectory / (OperatingSystem.IsWindows() ? $"{name}.exe" : name);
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
        return start;
    }
}
