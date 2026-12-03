using System.Net;
using System.Text;

namespace Gaya.Tests;

/// <summary>
/// Listing a registry's bricks with every version, and the presentation a store adds from its package pages, served
/// here from memory by an HTTP handler.
/// </summary>
public sealed class RegistryListingTests : IDisposable
{
    const string Index = """
        { "format": 1, "claims": {},
          "bricks": {
            "user.mateo.plain": { "versions": { "2.0.0": { "url": "p.brick", "integrity": "sha256-p" } } },
            "user.mateo.rules": { "versions": {
              "0.9.0": { "url": "a.brick", "integrity": "sha256-a" },
              "1.0.0": { "url": "b.brick", "integrity": "sha256-b",
                         "variants": { "source": { "url": "b.brick", "integrity": "sha256-b" }, "turian5.0": { "url": "c.brick", "integrity": "sha256-c" } } },
              "1.1.0": { "url": "d.brick", "integrity": "sha256-d", "yanked": true } } } } }
        """;

    const string Address = "https://store.test/";

    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-registry-listing-{Guid.NewGuid():N}");

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Every version is listed newest first, a withdrawn one is never the latest, the published forms are kept, and a
    /// store's page supplies the newest version's manifest and archive size; a brick the store has no page for is
    /// still listed.
    /// </summary>
    [Fact]
    public async Task StoresAddPresentationToEveryListedVersion()
    {
        var registry = new ScopedRegistry { Name = "local", Url = $"{Address}v1", AllowUnsigned = true };

        var catalog = await BrickRegistries.ListAsync([registry], StoreHttp(), TestContext.Current.CancellationToken);

        Assert.Empty(catalog.Problems);
        var rules = catalog.Bricks.Single(static b => b.Id == "user.mateo.rules");
        Assert.Equal(["1.1.0", "1.0.0", "0.9.0"], rules.Versions.Select(static v => v.Version));
        Assert.Equal("1.0.0", rules.Latest);
        Assert.True(rules.Versions[0].Yanked);
        Assert.Equal(["source", "turian5.0"], rules.Versions[1].Variants);
        Assert.Equal(1234, rules.Versions[1].Size);
        Assert.Contains("Rules Engine", rules.ManifestJson, StringComparison.Ordinal);
        Assert.Equal("# Rules", rules.Presentation!.Readme);
        var cover = Assert.Single(rules.Presentation.Media);
        Assert.Equal("https://store.test/api/v1/media/1", cover.Url);
        Assert.True(cover.IsCover);
        Assert.Equal("cover.png", cover.ArchivePath);
        var plain = catalog.Bricks.Single(static b => b.Id == "user.mateo.plain");
        Assert.Null(plain.ManifestJson);
        Assert.Null(plain.Presentation);
        Assert.Equal("2.0.0", plain.Latest);
    }

    /// <summary>A registry that cannot be read is reported, while the others still list their bricks.</summary>
    [Fact]
    public async Task UnreadableRegistriesAreReported()
    {
        var missing = new ScopedRegistry { Name = "missing", Url = Path.Combine(root, "nowhere"), AllowUnsigned = true };
        var registry = new ScopedRegistry { Name = "local", Url = $"{Address}v1", AllowUnsigned = true };

        var catalog = await BrickRegistries.ListAsync([missing, registry], StoreHttp(), TestContext.Current.CancellationToken);

        Assert.StartsWith("Registry missing:", Assert.Single(catalog.Problems), StringComparison.Ordinal);
        Assert.Equal(2, catalog.Bricks.Count);
    }

    /// <summary>One stored version is deleted with its recorded origin; a folder outside the store is refused.</summary>
    [Fact]
    public void StoresDeleteOneVersion()
    {
        var store = new PackageStore(Path.Combine(root, "store"));
        var folder = Path.Combine(store.Root, "user.mateo.rules@a");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "package.json"), "{}");
        File.SetAttributes(Path.Combine(folder, "package.json"), FileAttributes.ReadOnly);
        store.RecordOrigin(folder, "registry:local");
        var kept = Path.Combine(store.Root, "user.mateo.rules@b");
        Directory.CreateDirectory(kept);

        Assert.True(store.Delete(folder));

        Assert.False(Directory.Exists(folder));
        Assert.Null(store.ReadOrigin(folder));
        Assert.True(Directory.Exists(kept));
        Assert.False(store.Delete(folder));
        Assert.Throws<PackageException>(() => store.Delete(root));
        Assert.Throws<PackageException>(() => store.Delete(Path.Combine(store.Root, ".origins")));
    }

    /// <summary>An HTTP client answering for the store in memory: its index, its catalog, and a page for one brick.</summary>
    static HttpClient StoreHttp()
    {
        var rules = new PackageManifest { Name = "user.mateo.rules", Version = SemanticVersion.Parse("1.0.0"), DisplayName = "Rules Engine" };
        var page = new JsonObject
        {
            ["packageId"] = "user.mateo.rules",
            ["versions"] = new JsonArray(
                new JsonObject { ["version"] = "1.0.0", ["sizeBytes"] = 1234, ["manifestJson"] = rules.ToJson() },
                new JsonObject { ["version"] = "1.1.0", ["sizeBytes"] = 99, ["yanked"] = true }),
            ["presentation"] = new JsonObject
            {
                ["readme"] = new JsonObject { ["markdown"] = "# Rules", ["source"] = "release" },
                ["media"] = new JsonArray(new JsonObject
                {
                    ["kind"] = "image",
                    ["url"] = "/api/v1/media/1",
                    ["caption"] = "Cover",
                    ["isCover"] = true,
                    ["position"] = 1,
                    ["archivePath"] = "cover.png",
                }),
            },
        }.ToJsonString();
        return new HttpClient(new StoreHandler(page));
    }

    /// <summary>Answers the store's paths from memory and everything else with 404.</summary>
    sealed class StoreHandler(string page) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = request.RequestUri!.AbsolutePath switch
            {
                "/v1/index.json" => (HttpStatusCode.OK, Index),
                "/api/v1/packages" => (HttpStatusCode.OK, """{ "items": [], "total": 2 }"""),
                "/api/v1/packages/user.mateo.rules" => (HttpStatusCode.OK, page),
                _ => (HttpStatusCode.NotFound, ""),
            };
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) });
        }
    }
}
