namespace Turian.Tests;

/// <summary>A brick's README, screenshots and video links: declared, packed, limited and never imported.</summary>
public sealed class BrickPresentationTests : IDisposable
{
    const int Kilobyte = 1024;
    const int Megabyte = 1024 * 1024;

    readonly string root = Path.Combine(Path.GetTempPath(), $"turian-presentation-{Guid.NewGuid():N}");
    readonly string brick;

    /// <summary>Creates a brick with one imported asset and no presentation.</summary>
    public BrickPresentationTests()
    {
        brick = Path.Combine(root, "com.acme.shots");
        Directory.CreateDirectory(Path.Combine(brick, "Runtime"));
        File.WriteAllText(Path.Combine(brick, "Runtime", "Rule.txt"), "rule");
        File.WriteAllText(Path.Combine(brick, "Runtime", "Rule.txt.meta"), $$"""{ "Id": "{{Guid.NewGuid()}}" }""");
        Save(null);
    }

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>A brick with a README, two screenshots and a video link packs; the archive holds the files.</summary>
    [Fact]
    public void PacksReadmeImagesAndVideo()
    {
        WriteText("README.md", "# Shots");
        WriteImage("one.png", Png(100));
        WriteImage("shots/two.jpg", Jpeg(100));
        Save(new PackagePresentation
        {
            Readme = "README.md",
            Images = [new PresentationImage("one.png", "Cover"), new PresentationImage("shots/two.jpg")],
            Videos = [new PresentationVideo("https://example.com/demo.mp4")],
        });

        var packed = BrickService.Pack(brick, Path.Combine(root, "out"));

        using var zip = ZipFile.OpenRead(packed.Path);
        var names = zip.Entries.Select(static e => e.FullName).ToList();
        Assert.Contains("Brick~/Presentation/README.md", names);
        Assert.Contains("Brick~/Presentation/one.png", names);
        Assert.Contains("Brick~/Presentation/shots/two.jpg", names);
        var presentation = BrickArchive.ReadManifest(packed.Path).Presentation!;
        Assert.Equal("README.md", presentation.Readme);
        Assert.Equal(["one.png", "shots/two.jpg"], presentation.Images!.Select(static i => i.Path));
        Assert.Equal("Cover", presentation.Images![0].Caption);
        Assert.Equal("https://example.com/demo.mp4", Assert.Single(presentation.Videos!).Url);
    }

    /// <summary>A reader takes the manifest, README and images out of the archive; a video is not a file.</summary>
    [Fact]
    public void ReadsPresentationFromTheArchive()
    {
        WriteText("README.md", "# Shots");
        WriteImage("one.png", Png(64));
        WriteImage("poster.webp", Webp(64));
        Save(new PackagePresentation
        {
            Images = [new PresentationImage("one.png")],
            Videos = [new PresentationVideo("https://example.com/demo.mp4", "poster.webp")],
        });
        var packed = BrickService.Pack(brick, Path.Combine(root, "out"));

        var content = BrickPresentation.Read(packed.Path);

        Assert.Equal("com.acme.shots", content.Manifest.Name);
        Assert.Equal("# Shots", content.Readme);
        Assert.Equal(["one.png", "poster.webp"], content.Images.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Png(64), content.Images["one.png"]);
    }

    /// <summary>An archive without presentation yields none.</summary>
    [Fact]
    public void ReadsNothingWithoutPresentation()
    {
        var content = BrickPresentation.Read(BrickService.Pack(brick, Path.Combine(root, "out")).Path);

        Assert.Null(content.Readme);
        Assert.Empty(content.Images);
    }

    /// <summary>An oversized image is rejected by verify and by pack, naming the file and the limit.</summary>
    [Fact]
    public void RejectsOversizedImage()
    {
        WriteImage("big.png", Png(2 * Megabyte + 1));
        Save(new PackagePresentation { Images = [new PresentationImage("big.png")] });

        var issue = Assert.Single(BrickVerifier.Verify(brick));
        Assert.Contains("big.png", issue, StringComparison.Ordinal);
        Assert.Contains((2 * Megabyte).ToString(CultureInfo.InvariantCulture), issue, StringComparison.Ordinal);
        var error = Assert.Throws<PackageException>(() => BrickService.Pack(brick, Path.Combine(root, "out")));
        Assert.Contains("big.png", error.Message, StringComparison.Ordinal);
        Assert.Contains("limit", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A video that is not an https link is rejected, naming the URL and the limit.</summary>
    [Theory]
    [InlineData("http://example.com/demo.mp4")]
    [InlineData("ftp://example.com/demo.mp4")]
    [InlineData("demo.mp4")]
    public void RejectsVideoWithoutHttps(string url)
    {
        Save(new PackagePresentation { Videos = [new PresentationVideo(url)] });

        var issue = Assert.Single(BrickVerifier.Verify(brick));
        Assert.Contains($"'{url}'", issue, StringComparison.Ordinal);
        Assert.Contains("https", issue, StringComparison.Ordinal);
        Assert.Throws<PackageException>(() => BrickService.Pack(brick, Path.Combine(root, "out")));
    }

    /// <summary>A brick without presentation verifies and packs with no presentation entry.</summary>
    [Fact]
    public void BrickWithoutPresentationIsUnchanged()
    {
        Assert.Empty(BrickVerifier.Verify(brick));

        var packed = BrickService.Pack(brick, Path.Combine(root, "out"));

        Assert.Null(packed.Manifest.Presentation);
        using var zip = ZipFile.OpenRead(packed.Path);
        Assert.DoesNotContain(zip.Entries, static e => e.FullName.Contains("Presentation", StringComparison.Ordinal));
        using var reader = new StreamReader(zip.GetEntry("package.json")!.Open());
        Assert.False(JsonNode.Parse(reader.ReadToEnd())!.AsObject().ContainsKey("presentation"));
    }

    /// <summary>An installed brick imports none of its presentation files, even with a .meta beside them.</summary>
    [Fact]
    public void InstallImportsNoPresentationFile()
    {
        WriteText("README.md", "# Shots");
        WriteImage("one.png", Png(64));
        File.WriteAllText(Path.Combine(brick, "Brick~", "Presentation", "one.png.meta"),
            $$"""{ "Id": "{{Guid.NewGuid()}}" }""");
        Save(new PackagePresentation { Images = [new PresentationImage("one.png")] });
        Assert.Empty(BrickVerifier.Verify(brick));
        var packed = BrickService.Pack(brick, Path.Combine(root, "out"));
        var installed = Path.Combine(root, "installed");
        BrickArchive.Extract(packed.Path, installed);

        var resolved = new ResolvedPackage(packed.Manifest.Name, packed.Manifest, installed, PackageOrigin.File,
            $"file:{packed.Path}", null, null, 1, false);

        Assert.Equal(["Runtime/Rule.txt"], BrickAssetCopy.Assets(resolved));
    }

    /// <summary>The README, image count, total size and image format sit at their limits.</summary>
    [Fact]
    public void LimitsAcceptTheirEdge()
    {
        WriteText("README.md", new string('a', 256 * Kilobyte));
        for (var i = 0; i < 4; i++)
        {
            WriteImage($"{i}.png", Png(2 * Megabyte));
        }

        WriteImage("a.jpg", Jpeg(10));
        WriteImage("b.webp", Webp(16));
        WriteImage("c.png", Png(10));
        WriteImage("d.png", Png(10));
        Save(new PackagePresentation
        {
            Images = [.. Enumerable.Range(0, 4).Select(static i => new PresentationImage($"{i}.png")),
                new PresentationImage("a.jpg"), new PresentationImage("b.webp"), new PresentationImage("c.png"),
                new PresentationImage("d.png")],
        });

        Assert.Empty(BrickVerifier.Verify(brick));
    }

    /// <summary>A README of 256 KB plus one byte is rejected, naming the file.</summary>
    [Fact]
    public void RejectsReadmeOverTheLimit()
    {
        WriteText("README.md", new string('a', 256 * Kilobyte + 1));
        Save(new PackagePresentation { Readme = "README.md" });

        var issue = Assert.Single(BrickVerifier.Verify(brick));
        Assert.Contains("README.md", issue, StringComparison.Ordinal);
        Assert.Contains((256 * Kilobyte).ToString(CultureInfo.InvariantCulture), issue, StringComparison.Ordinal);
    }

    /// <summary>Nine images are rejected, and a poster counts as an image.</summary>
    [Theory]
    [InlineData(9, false)]
    [InlineData(8, true)]
    public void RejectsMoreThanEightImagesPosterIncluded(int images, bool withPoster)
    {
        var declared = new List<PresentationImage>();
        for (var i = 0; i < images; i++)
        {
            WriteImage($"{i}.png", Png(10));
            declared.Add(new PresentationImage($"{i}.png"));
        }

        WriteImage("poster.png", Png(10));
        Save(new PackagePresentation
        {
            Images = declared,
            Videos = withPoster ? [new PresentationVideo("https://example.com/v", "poster.png")] : null,
        });

        Assert.Contains("limit is 8", Assert.Single(BrickVerifier.Verify(brick)), StringComparison.Ordinal);
    }

    /// <summary>All files of the presentation folder together may use 10 MB and not one byte more.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void TotalSizeEdge(int extraBytes, bool accepted)
    {
        var images = new List<PresentationImage>();
        for (var i = 0; i < 5; i++)
        {
            WriteImage($"{i}.png", Png(2 * Megabyte));
            images.Add(new PresentationImage($"{i}.png"));
        }

        if (extraBytes > 0)
        {
            WriteText("notes.txt", "x");
        }

        Save(new PackagePresentation { Images = images });

        var issues = BrickVerifier.Verify(brick);
        Assert.Equal(accepted, issues.Count == 0);
        if (!accepted)
        {
            Assert.Contains((10 * Megabyte).ToString(CultureInfo.InvariantCulture), Assert.Single(issues),
                StringComparison.Ordinal);
        }
    }

    /// <summary>A file that is not PNG, JPEG or WebP, a missing file and an escaping path are rejected.</summary>
    [Fact]
    public void RejectsWrongFormatMissingAndEscapingImages()
    {
        WriteImage("fake.png", "GIF89a-not-an-image"u8.ToArray());
        Save(new PackagePresentation
        {
            Images =
            [
                new PresentationImage("fake.png"), new PresentationImage("gone.png"),
                new PresentationImage("../out.png"),
            ],
        });

        var issues = BrickVerifier.Verify(brick);

        Assert.Equal(3, issues.Count);
        Assert.Contains(issues, static i => i.Contains("'fake.png'", StringComparison.Ordinal)
                                            && i.Contains("PNG, JPEG or WebP", StringComparison.Ordinal));
        Assert.Contains(issues, static i => i.Contains("'gone.png'", StringComparison.Ordinal));
        Assert.Contains(issues, static i => i.Contains("'../out.png'", StringComparison.Ordinal));
    }

    /// <summary>A declared README that is missing is an error; the default README is optional.</summary>
    [Fact]
    public void ExplicitReadmeMustExist()
    {
        Save(new PackagePresentation());
        Assert.Empty(BrickVerifier.Verify(brick));

        Save(new PackagePresentation { Readme = "README.md" });
        Assert.Contains("README.md", Assert.Single(BrickVerifier.Verify(brick)), StringComparison.Ordinal);
    }

    /// <summary>brick new writes a README and an empty presentation declaration that verifies.</summary>
    [Fact]
    public void NewScaffoldsReadmeAndDeclaration()
    {
        var created = BrickService.New(root, "com.acme.fresh");

        var manifest = PackageManifest.Load(created, ["gaya", ProjectPackages.HostName]);
        Assert.Equal("README.md", manifest.Presentation!.Readme);
        Assert.Empty(manifest.Presentation.Images ?? []);
        Assert.Empty(manifest.Presentation.Videos ?? []);
        Assert.Equal(["Brick~/Presentation"], manifest.RolePaths(BrickLayout.Presentation));
        Assert.True(File.Exists(Path.Combine(created, "Brick~", "Presentation", "README.md")));
        Assert.Empty(BrickVerifier.Verify(created));
    }

    void Save(PackagePresentation? presentation) => new PackageManifest
    {
        Name = "com.acme.shots",
        UsesId = true,
        Version = SemanticVersion.Parse("1.0.0"),
        Roles = new Dictionary<string, JsonElement>
        {
            [BrickLayout.Presentation] = JsonSerializer.SerializeToElement("Brick~/Presentation"),
        },
        Presentation = presentation,
    }.Save(brick);

    void WriteText(string name, string text) => WriteImage(name, Encoding.UTF8.GetBytes(text));

    void WriteImage(string name, byte[] bytes)
    {
        var path = Path.Combine(brick, "Brick~", "Presentation", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    static byte[] Png(int size) => Padded([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], size);

    static byte[] Jpeg(int size) => Padded([0xFF, 0xD8, 0xFF, 0xE0], size);

    static byte[] Webp(int size) => Padded([.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8], size);

    static byte[] Padded(byte[] head, int size)
    {
        var bytes = new byte[size];
        head.CopyTo(bytes, 0);
        return bytes;
    }
}
