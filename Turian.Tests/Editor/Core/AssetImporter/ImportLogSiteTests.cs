namespace Turian.Tests;

/// <summary>Drives the failure and cleanup paths of the importer and checks what their log lines name.</summary>
[Collection(SerialTests.Name)]
public sealed class ImportLogSiteTests : IDisposable
{
    static readonly Guid BinaryChild = Guid.Parse("b1b1b1b1-0000-4000-8000-000000000001");
    static readonly Guid JsonChild = Guid.Parse("b1b1b1b1-0000-4000-8000-000000000002");

    readonly string root = Directory.CreateTempSubdirectory("turian-log-site-").FullName;
    readonly CapturingLogFactory logs = new();
    readonly AssetDatabase database = new();

    /// <summary>Opts the project out of the renderer brick and creates its asset folder.</summary>
    public ImportLogSiteTests()
    {
        ProjectPackages.OptOutOfDefault(root, ProjectPackages.RenderBrick);
        Directory.CreateDirectory(Assets);
    }

    string Assets => Path.Combine(root, "Assets");

    /// <summary>Restores any permission a test removed, then deletes the project.</summary>
    public void Dispose()
    {
        foreach (var directory in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).Append(Assets))
        {
            RestoreWrite(directory);
        }

        Directory.Delete(root, recursive: true);
    }

    /// <summary>A failed child enumeration is named by its source and id, relative to the project.</summary>
    [Fact]
    public void ChildEnumerationFailure_NamesTheSource()
    {
        var id = Import("fails.logchild", "enumerate-fails");

        Assert.Contains($"Importer ChildLogImporter failed to enumerate child assets for Assets/fails.logchild ({id})",
            logs.At(LogLevel.Warning));
    }

    /// <summary>A child that cannot be written is named with the source it belongs to.</summary>
    [Fact]
    public void ChildWriteFailure_NamesTheSource()
    {
        var id = Import("write.logchild", "write-fails");

        Assert.Contains($"Failed to write child asset {JsonChild} of Assets/write.logchild ({id})",
            logs.At(LogLevel.Warning));
    }

    /// <summary>Registered children are counted against the source, whatever their payload kind.</summary>
    [Fact]
    public void RegisteredChildren_AreCountedAgainstTheSource()
    {
        var id = Import("mixed.logchild", "mixed");

        Assert.Contains($"Registered 2 child assets for Assets/mixed.logchild ({id}); pruned 0 stale",
            logs.At(LogLevel.Debug));
        var children = Path.Combine(AssetImporter.ImportDirectoryOf(root, id), "children");
        Assert.True(File.Exists(Path.Combine(children, $"{BinaryChild:N}.bin")));
    }

    /// <summary>A source whose importer finds no children registers none and logs nothing about them.</summary>
    [Fact]
    public void NoChildren_LogNothingAboutThem()
    {
        _ = Import("none.logchild", "empty");

        Assert.DoesNotContain(
            logs.Messages, static message => message.Contains("child asset", StringComparison.Ordinal));
    }

    /// <summary>An unreadable cached prefab is reported with its source path and id, not its cache path.</summary>
    [Fact]
    public void PrefabIndexFailure_NamesTheSource()
    {
        var (importer, record) = ImportPrefab();
        File.WriteAllText(record.ResolveContentPath(), "{");

        importer.ReIndexAllPrefabs();

        Assert.Contains(logs.At(LogLevel.Warning), message => message.StartsWith(
            $"Failed to index component types for prefab Assets/p.prefab ({record.AssetId}): ",
            StringComparison.Ordinal));
        importer.Dispose();
    }

    /// <summary>A prefab naming a component type not loaded yet defers its index and names its source.</summary>
    [Fact]
    public void PrefabIndexDeferred_NamesTheSource()
    {
        var (importer, record) = ImportPrefab();
        File.WriteAllText(record.ResolveContentPath(), "{\"__TypeId\":\"deadbeef-dead-4dea-bdea-deadbeefdead\"}");

        importer.ReIndexAllPrefabs();

        Assert.Contains(logs.At(LogLevel.Debug), message => message.StartsWith(
            "Deferring component-type indexing for prefab ", StringComparison.Ordinal)
            && message.Contains($"({record.AssetId})", StringComparison.Ordinal)
            && !message.Contains(root, StringComparison.Ordinal));
        importer.Dispose();
    }

    /// <summary>Imported files that cannot be deleted are named by source and relative cache folder.</summary>
    [Fact]
    public void ImportedFilesThatCannotBeDeleted_AreNamedBySource()
    {
        Assert.SkipUnless(CanDenyWrites, "Needs a POSIX file system and a user that is not root.");
        var id = Import("kept.txt", "kept");
        var directory = AssetImporter.ImportDirectoryOf(root, id);
        var locked = Directory.CreateDirectory(Path.Combine(directory, "locked")).FullName;
        File.WriteAllText(Path.Combine(locked, "payload"), "stays");
        DenyWrite(locked);

        Delete("kept.txt");

        var expected = $"Failed to delete the imported files of Assets/kept.txt ({id}): .Cache/Assets/by-guid/{id:N}";
        Assert.Contains(expected, logs.At(LogLevel.Warning));
    }

    /// <summary>A meta file that cannot be deleted is named by its project-relative path.</summary>
    [Fact]
    public void MetaFileThatCannotBeDeleted_IsNamedRelatively()
    {
        Assert.SkipUnless(CanDenyWrites, "Needs a POSIX file system and a user that is not root.");
        _ = Import("meta.txt", "meta");

        Delete("meta.txt", () => DenyWrite(Assets));

        Assert.Contains("Access denied while deleting asset meta file Assets/meta.txt.meta", logs.At(LogLevel.Warning));
    }

    /// <summary>A damaged catalog is reported with the project folder name and the relative assets folder.</summary>
    [Fact]
    public void DamagedCatalog_IsReportedWithoutAbsolutePaths()
    {
        File.WriteAllText(Path.Combine(Assets, "note.txt"), "note");
        Directory.CreateDirectory(Path.Combine(root, ".Cache"));
        File.WriteAllText(Path.Combine(root, ".Cache", "assetCatalog.json"), "{");
        var settings = new AppSettings { ProjectAbsoluteDir = root };
        using var importer = new AssetImporter(logs.CreateLogger("Import"), database, new SettingsService());
        using var services = new ServiceCollection().AddSingleton(importer).BuildServiceProvider();
        var session = new ProjectSession(services, logs.CreateLogger("Session"));

        typeof(ProjectSession).GetMethod("RestoreAssetCatalog", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(session, [database, settings, null]);

        var name = Path.GetFileName(root);
        Assert.Contains($"The asset catalog of the project {name} is damaged; reimporting Assets to rebuild it",
            logs.At(LogLevel.Warning));
        Assert.Contains(logs.At(LogLevel.Information), static message => message.StartsWith(
            "Asset catalog rebuilt: ", StringComparison.Ordinal));
    }

    /// <summary>A catalog that cannot be rebuilt is reported as an error and the session carries on.</summary>
    [Fact]
    public void CatalogThatCannotBeRebuilt_IsReportedAsAnError()
    {
        Directory.CreateDirectory(Path.Combine(root, ".Cache"));
        File.WriteAllText(Path.Combine(root, ".Cache", "assetCatalog.json"), "{");
        var settings = new AppSettings { ProjectAbsoluteDir = root };
        using var services = new ServiceCollection().BuildServiceProvider();
        var session = new ProjectSession(services, logs.CreateLogger("Session"));

        typeof(ProjectSession).GetMethod("RestoreAssetCatalog", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(session, [database, settings, null]);

        Assert.Contains(logs.At(LogLevel.Error), static message => message.StartsWith(
            "Could not rebuild the asset catalog", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.Contains(root, StringComparison.Ordinal));
    }

    static bool CanDenyWrites => !OperatingSystem.IsWindows() && Environment.UserName != "root";

    static void DenyWrite(string directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
    }

    static void RestoreWrite(string directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    Guid Import(string name, string content)
    {
        var path = Path.Combine(Assets, name);
        File.WriteAllText(path, content);
        using var importer = new AssetImporter(logs.CreateLogger("Import"), database, new SettingsService());
        importer.GenerateMetaFiles(Assets);
        return Asset.Load(path + ".meta")!.Id;
    }

    (AssetImporter Importer, AssetRecord Record) ImportPrefab()
    {
        File.WriteAllText(Path.Combine(Assets, "p.prefab"), Serializer.Serialize(new Node { Name = "Root" }));
        var importer = new AssetImporter(logs.CreateLogger("Import"), database, new SettingsService());
        importer.GenerateMetaFiles(Assets);
        var record = database.GetAssetsSnapshot()
            .Single(static candidate => candidate.SourceRelativePath.EndsWith("p.prefab"));
        return (importer, record);
    }

    void Delete(string name, Action? beforeHandling = null)
    {
        using var importer = new AssetImporter(logs.CreateLogger("Import"), database, new SettingsService());
        importer.GenerateMetaFiles(Assets);
        File.Delete(Path.Combine(Assets, name));
        beforeHandling?.Invoke();
        typeof(AssetImporter).GetMethod("HandleDeletedAsset", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(importer, [Path.Combine(Assets, name)]);
    }

    /// <summary>An importer whose children and failures follow the content of the source file.</summary>
    public sealed class ChildLogImporter : IAssetImporter
    {
        /// <inheritdoc/>
        public bool IsValid(string filePath) => filePath.EndsWith(".logchild", StringComparison.Ordinal);

        /// <inheritdoc/>
        public Asset CreateAsset(string filePath) => new ModelImportAsset { RelativePath = filePath };

        /// <inheritdoc/>
        public IEnumerable<Asset> CreateChildAssets(Guid parentAssetId, string filePath, IAssetImportContext context) =>
            File.ReadAllText(filePath) switch
            {
                "enumerate-fails" => throw new InvalidOperationException("The model could not be read."),
                "write-fails" => [new Asset { Id = JsonChild }],
                "mixed" =>
                [
                    new Asset { Id = Guid.Empty },
                    new Asset { Id = BinaryChild },
                    new Asset { Id = BinaryChild },
                    new Asset { Id = JsonChild },
                ],
                _ => [],
            };

        /// <inheritdoc/>
        public string? CreateChildAssetContent(Guid parentAssetId, Asset child, string filePath) =>
            File.ReadAllText(filePath) == "write-fails" ? throw new IOException("The disk is full.") : null;

        /// <inheritdoc/>
        public byte[]? CreateChildAssetBinaryContent(Guid parentAssetId, Asset child, string filePath) =>
            child.Id == BinaryChild ? [1, 2, 3] : null;
    }
}
