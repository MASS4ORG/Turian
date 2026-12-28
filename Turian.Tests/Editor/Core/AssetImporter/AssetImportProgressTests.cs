namespace Turian.Tests;

/// <summary>Verifies that initial project imports report filenames and actual batch counters.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetImportProgressTests
{
    /// <summary>The monitoring scan reports import and indexing counts without an implicit unobserved constructor scan.</summary>
    [Fact]
    public void InitialImportReportsBothBatchPhases()
    {
        var root = Path.Combine(Path.GetTempPath(), $"turian-import-progress-{Guid.NewGuid():N}");
        var assets = Path.Combine(root, "Assets");
        Directory.CreateDirectory(assets);
        try
        {
            File.WriteAllText(Path.Combine(assets, "one.txt"), "one");
            File.WriteAllText(Path.Combine(assets, "two.txt"), "two");
            // Opts out of the default render brick, so the scan holds only the project's two files.
            new ProjectManifest { Dependencies = { [ProjectPackages.RenderBrick] = null } }.Save(root);
            var settings = new SettingsService();
            var database = new AssetDatabase();
            using var importer = new AssetImporter(NullLogger.Instance, database, settings);
            importer.StartMonitoring(cancellationToken: TestContext.Current.CancellationToken);
            settings.Set(new AppSettings());
            importer.StartMonitoring(cancellationToken: TestContext.Current.CancellationToken);
            settings.Set(new AppSettings { ProjectAbsoluteDir = Path.Combine(root, "missing") });
            importer.StartMonitoring(cancellationToken: TestContext.Current.CancellationToken);
            settings.Set(new AppSettings { ProjectAbsoluteDir = root });
            var progress = Substitute.For<IProgressSink>();
            var importing = Substitute.For<IProgressScope>();
            var indexing = Substitute.For<IProgressScope>();
            progress.BeginChild(BackgroundTaskKind.Scan, "Checking assets").Returns(importing);
            progress.BeginChild(BackgroundTaskKind.Import, "Indexing assets").Returns(indexing);
            importer.StartMonitoring(progress, TestContext.Current.CancellationToken);
            importer.StartMonitoring(progress, TestContext.Current.CancellationToken);
            importing.Received().Units(0, 2);
            importing.Received().Units(1, 2);
            importing.Received().Units(2, 2);
            importing.Received().Report(0, "one.txt");
            importing.Received().Report(0, "two.txt");
            indexing.Received().Units(0, 2);
            indexing.Received().Units(2, 2);
            importing.Received().Dispose();
            indexing.Received().Dispose();
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Cancelling an initial import stops scanning, keeps the catalog consistent, and resumes only remaining files.</summary>
    [Fact]
    public void CancelledImportLeavesConsistentCacheAndResumes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"turian-import-cancel-{Guid.NewGuid():N}");
        var assets = Path.Combine(root, "Assets");
        Directory.CreateDirectory(assets);
        try
        {
            File.WriteAllText(Path.Combine(assets, "a.txt"), "a");
            File.WriteAllText(Path.Combine(assets, "b.txt"), "b");
            new ProjectManifest { Dependencies = { [ProjectPackages.RenderBrick] = null } }.Save(root);
            var settings = new SettingsService();

            var database = new AssetDatabase();
            using var firstImporter = new AssetImporter(NullLogger.Instance, database, settings);
            settings.Set(new AppSettings { ProjectAbsoluteDir = root });
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var progress = Substitute.For<IProgressSink>();
            var importing = Substitute.For<IProgressScope>();
            var indexing = Substitute.For<IProgressScope>();
            progress.BeginChild(BackgroundTaskKind.Scan, "Checking assets").Returns(importing);
            progress.BeginChild(BackgroundTaskKind.Import, "Indexing assets").Returns(indexing);
            importing.When(x => x.Units(1, 2)).Do(_ => cts.Cancel());

            Assert.ThrowsAny<OperationCanceledException>(() => firstImporter.StartMonitoring(progress, cts.Token));
            firstImporter.StopMonitoring();

            var reloaded = new AssetDatabase();
            Assert.Equal(AssetCatalogLoadStatus.Loaded, reloaded.LoadCatalogFromProject(root));
            Assert.Single(reloaded.Assets);

            using var secondImporter = new AssetImporter(NullLogger.Instance, reloaded, settings);
            secondImporter.StartMonitoring(cancellationToken: TestContext.Current.CancellationToken);
            secondImporter.StopMonitoring();
            Assert.Equal(2, reloaded.Assets.Count);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Parallel import handles batches above the parallel threshold cleanly and indexes all assets.</summary>
    [Fact]
    public void ParallelBatchImportIndexesEveryAsset()
    {
        var root = Path.Combine(Path.GetTempPath(), $"turian-import-parallel-{Guid.NewGuid():N}");
        var assets = Path.Combine(root, "Assets");
        Directory.CreateDirectory(assets);
        try
        {
            for (var i = 0; i < 12; i++)
            {
                File.WriteAllText(Path.Combine(assets, $"file-{i:D2}.txt"), $"content-{i}");
            }

            new ProjectManifest { Dependencies = { [ProjectPackages.RenderBrick] = null } }.Save(root);
            var settings = new SettingsService();
            var database = new AssetDatabase();
            using var importer = new AssetImporter(NullLogger.Instance, database, settings);
            settings.Set(new AppSettings { ProjectAbsoluteDir = root });
            importer.StartMonitoring(cancellationToken: TestContext.Current.CancellationToken);
            importer.StopMonitoring();

            Assert.Equal(12, database.Assets.Count);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
