namespace Build;

/// <summary>
/// Produces independently installable Debian packages for the shared runtime, CLI, and Studio.
/// </summary>
sealed partial class Build
{
    static readonly IReadOnlyDictionary<string, string> DebianArchitectures =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["linux-x64"] = "amd64",
            ["linux-arm64"] = "arm64"
        };

    string DebianArchitecture => DebianArchitectures[RuntimeIdentifier];

    public Target DebianPackage => td => td
        .DependsOn(Publish)
        .OnlyWhenStatic(() => DebianArchitectures.ContainsKey(RuntimeIdentifier))
        .Executes(() =>
        {
            var stagingRoot = (AbsolutePath)Directory.CreateTempSubdirectory("turian-debian-").FullName;
            try
            {
                BuildCommonPackage(stagingRoot / "common");
                BuildApplicationPackage(stagingRoot / "cli", "turian-cli", "Turian command-line tools");
                AddStudioDesktopEntry(stagingRoot / "studio");
                BuildApplicationPackage(stagingRoot / "studio", "turian-studio", "Turian graphical editor");
            }
            finally
            {
                stagingRoot.DeleteDirectory();
            }
        });

    void BuildCommonPackage(AbsolutePath packageRoot)
    {
        var applicationDirectory = DebianInstallDirectory(packageRoot) / Version;
        applicationDirectory.CreateDirectory();
        ProcessTasks.StartProcess("cp", $"-a \"{PublishedApplicationDirectory}/.\" \"{applicationDirectory}\"")
            .AssertZeroExitCode();
        WriteDebianMetadata(packageRoot, "turian-common", "dotnet-runtime-11.0, libfontconfig1, libvulkan1",
            "Turian shared libraries", "Shared managed and native libraries used by Turian tools.");
        WriteDebianInstallScripts(packageRoot);
        BuildDebianArchive(packageRoot, "turian-common");
    }

    // The package adds a stable launcher and a wrapper on the PATH.
    void BuildApplicationPackage(AbsolutePath packageRoot, string packageName, string summary)
    {
        var applicationDirectory = DebianInstallDirectory(packageRoot);
        applicationDirectory.CreateDirectory();
        (PublishedInstallDirectory / packageName).Copy(applicationDirectory / packageName, ExistsPolicy.FileOverwrite);
        var binaryDirectory = packageRoot / "usr" / "bin";
        binaryDirectory.CreateDirectory();
        var launcher = binaryDirectory / packageName;
        launcher.WriteAllText($"""
            #!/bin/sh
            exec /usr/lib/turian/{InstallDirectoryName}/{packageName} "$@"
            """ + "\n");
        ProcessTasks.StartProcess("chmod", $"0755 \"{launcher}\" \"{applicationDirectory / packageName}\"")
            .AssertZeroExitCode();
        WriteDebianMetadata(packageRoot, packageName, $"turian-common (= {Version}), dotnet-sdk-11.0",
            summary, "Turian is a .NET game engine and editor built on Gaya.");
        BuildDebianArchive(packageRoot, packageName);
    }

    static AbsolutePath DebianInstallDirectory(AbsolutePath packageRoot) =>
        packageRoot / "usr" / "lib" / "turian" / InstallDirectoryName;

    void WriteDebianInstallScripts(AbsolutePath packageRoot)
    {
        var postinst = packageRoot / "DEBIAN" / "postinst";
        File.WriteAllText(postinst, $$"""
            #!/bin/sh
            set -eu
            [ "$1" = configure ] || exit 0
            root="${DPKG_ROOT:-}/usr/lib/turian/{{InstallDirectoryName}}"
            stage=$(mktemp -d "$root/.install.XXXXXX")
            trap 'rm -rf "$stage"' EXIT
            printf '%s\n' '{{InstallMarker("deb")}}' > "$stage/install.json"
            printf '%s\n' '{{Version}}' > "$stage/current"
            chmod 0644 "$stage/install.json" "$stage/current"
            mv -fT "$stage/install.json" "$root/install.json"
            mv -fT "$stage/current" "$root/current"
            """ + "\n");
        var postrm = packageRoot / "DEBIAN" / "postrm";
        File.WriteAllText(postrm, $$"""
            #!/bin/sh
            set -eu
            [ "$1" = remove ] || [ "$1" = purge ] || exit 0
            root="${DPKG_ROOT:-}/usr/lib/turian/{{InstallDirectoryName}}"
            rm -f "$root/current" "$root/install.json"
            if [ -d "$root" ]; then rmdir --ignore-fail-on-non-empty "$root"; fi
            """ + "\n");
        ProcessTasks.StartProcess("chmod", $"0755 \"{postinst}\" \"{postrm}\"").AssertZeroExitCode();
    }

    void AddStudioDesktopEntry(AbsolutePath packageRoot)
    {
        var flatpakDirectory = BuildProjectDirectory / "packaging" / "flatpak";
        (flatpakDirectory / "org.MASS4.Turian.desktop").Copy(
            packageRoot / "usr" / "share" / "applications" / "org.MASS4.Turian.desktop", ExistsPolicy.FileOverwrite);
        (flatpakDirectory / "org.MASS4.Turian.svg").Copy(
            packageRoot / "usr" / "share" / "icons" / "hicolor" / "scalable" / "apps" / "org.MASS4.Turian.svg",
            ExistsPolicy.FileOverwrite);
    }

    void WriteDebianMetadata(AbsolutePath packageRoot, string packageName, string dependencies, string summary,
        string details)
    {
        var documentationDirectory = packageRoot / "usr" / "share" / "doc" / packageName;
        documentationDirectory.CreateDirectory();
        (RootDirectory / "docs" / "LICENSE.md").Copy(documentationDirectory / "copyright", ExistsPolicy.FileOverwrite);
        (packageRoot / "DEBIAN").CreateDirectory();
        (packageRoot / "DEBIAN" / "control").WriteAllText($"""
            Package: {packageName}
            Version: {Version}
            Architecture: {DebianArchitecture}
            Section: devel
            Priority: optional
            Maintainer: Bruno Massa <massa+turian@brunomassa.com>
            Depends: {dependencies}
            Homepage: https://github.com/MASS4ORG/Turian
            Description: {summary}
             {details}
            """ + "\n");
    }

    void BuildDebianArchive(AbsolutePath packageRoot, string packageName)
    {
        ArtifactsDirectory.CreateDirectory();
        var packageFile = DebianArchive(packageName);
        packageFile.DeleteFile();
        ProcessTasks.StartProcess("dpkg-deb", $"--build --root-owner-group \"{packageRoot}\" \"{packageFile}\"")
            .AssertZeroExitCode();
    }

    AbsolutePath DebianArchive(string packageName) => DebianArchive(packageName, DebianArchitecture);

    AbsolutePath DebianArchive(string packageName, string architecture) =>
        ArtifactsDirectory / $"{packageName}_{Version}_{architecture}.deb";
}
