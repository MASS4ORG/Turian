using Mass4.FontSubset;

namespace Turian.Tests;

/// <summary>
/// The build-time font pipeline: the subsetter keeps outlines and metrics of the glyphs it keeps, the source font is
/// verified and cached, and <c>generate</c> skips unchanged outputs. The embedded CJK subset stands in for the source
/// font, so nothing here downloads or needs an installed font.
/// </summary>
public sealed class FontSubsetToolTests : IDisposable
{
    const string Ja = "ja";

    readonly string folder = Path.Combine(Path.GetTempPath(), $"turian-fontsubset-{Guid.NewGuid():N}");
    readonly byte[] source;

    /// <summary>Creates the scratch folder and reads the embedded subset that serves as the source font.</summary>
    public FontSubsetToolTests()
    {
        Directory.CreateDirectory(folder);
        using var stream = StudioFonts.ReadEmbeddedCjk();
        source = stream.ToArray();
    }

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(folder, true);

    sealed class Handler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Requests++;
            return Task.FromResult(respond());
        }
    }

    SourceFont Pinned() => new("source.otf", "https://example.invalid/source.otf",
        Convert.ToHexStringLower(SHA256.HashData(source)));

    string Table()
    {
        var strings = Path.Combine(folder, "strings");
        Directory.CreateDirectory(strings);
        File.WriteAllText(Path.Combine(strings, "x.strings"),
            """{ "locale": "x", "entries": [ { "key": "k", "source": "k", "translation": "設定" } ] }""");
        return strings;
    }

    /// <summary>A subset keeps the outlines and advances of its glyphs and drops everything else.</summary>
    [Fact]
    public void SubsetKeepsOutlinesAndMetricsOfTheKeptGlyphs()
    {
        int[] codepoints = [0x8A2D, 0x5B9A, 0x3002, 0x41];
        var result = FontSubsetter.Subset(source, codepoints, "Test Family");

        Assert.Equal(3, result.Covered);
        Assert.Equal(4, result.Glyphs);
        Assert.Equal([0x41], result.Missing);
        using var original = SKTypeface.FromData(SKData.CreateCopy(source));
        using var subset = SKTypeface.FromData(SKData.CreateCopy(result.Font));
        Assert.Equal("Test Family", subset.FamilyName);
        using var originalFont = new SKFont(original, 24f);
        using var subsetFont = new SKFont(subset, 24f);
        foreach (var codepoint in codepoints.Take(3))
        {
            var text = char.ConvertFromUtf32(codepoint);
            var expected = originalFont.GetGlyphs(text)[0];
            var actual = subsetFont.GetGlyphs(text)[0];
            Assert.NotEqual(0, actual);
            Assert.Equal(originalFont.GetGlyphPath(expected).ToSvgPathData(), subsetFont.GetGlyphPath(actual).ToSvgPathData());
            Assert.Equal(originalFont.GetGlyphWidths(text)[0], subsetFont.GetGlyphWidths(text)[0]);
        }

        Assert.Equal(0, subsetFont.GetGlyphs("这")[0]);
        Assert.Equal(result.Font, FontSubsetter.Subset(source, codepoints, "Test Family").Font);
    }

    /// <summary>The subsetter and its readers reject what they cannot handle instead of writing a broken font.</summary>
    [Fact]
    public void UnsupportedFontsAreRejected()
    {
        Assert.Throws<InvalidDataException>(static () => new Sfnt(new byte[64]));
        Assert.Throws<InvalidDataException>(() => new Sfnt(source).Table("GSUB"));
        Assert.Throws<InvalidDataException>(() => CffData.ReadDict([255]));
    }

    /// <summary>A pinned download is verified, cached for the next run, and a bad or missing one fails with how to fix it.</summary>
    [Fact]
    public async Task SourceFontIsVerifiedAndCached()
    {
        var cache = Path.Combine(folder, "cache");
        var good = new Handler(() => new HttpResponseMessage { Content = new ByteArrayContent(source) });
        using var client = new HttpClient(good);

        var path = await Pinned().Obtain(cache, client);
        await Pinned().Obtain(cache, client);

        Assert.Equal(source, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(1, good.Requests);

        var other = Path.Combine(folder, "other");
        using var corrupt = new HttpClient(new Handler(() => new HttpResponseMessage { Content = new ByteArrayContent([1, 2, 3]) }));
        var mismatch = await Assert.ThrowsAsync<InvalidOperationException>(() => Pinned().Obtain(other, corrupt));
        Assert.Contains("SHA-256", mismatch.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(other));

        using var offline = new HttpClient(new Handler(static () => throw new HttpRequestException("no network")));
        var unreachable = await Assert.ThrowsAsync<InvalidOperationException>(() => Pinned().Obtain(other, offline));
        Assert.Contains("example.invalid", unreachable.Message, StringComparison.Ordinal);
        Assert.Contains("TURIAN_FONT_CACHE", unreachable.Message, StringComparison.Ordinal);
    }

    /// <summary><c>generate</c> builds the output once, skips it while its inputs are unchanged and removes stale outputs.</summary>
    [Fact]
    public async Task GenerateBuildsOnceAndSkipsUnchangedOutputs()
    {
        var strings = Table();
        var cache = Path.Combine(folder, "cache");
        var output = Path.Combine(folder, "fonts");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "old.otf.br"), "stale");
        var handler = new Handler(() => new HttpResponseMessage { Content = new ByteArrayContent(source) });
        using var client = new HttpClient(handler);
        IReadOnlyList<FontOutput> outputs = [new("test-ja", "Test CJK", [Ja], Pinned())];
        string[] args = ["generate", "--cache", cache, "--out", output, "--strings", strings];

        var first = new StringWriter();
        Assert.Equal(0, await FontSubsetTool.Run(args, first, TextWriter.Null, outputs, client));
        var built = File.ReadAllBytes(Path.Combine(output, "test-ja.otf.br"));
        var second = new StringWriter();
        Assert.Equal(0, await FontSubsetTool.Run(args, second, TextWriter.Null, outputs, client));

        Assert.Contains("glyphs", first.ToString(), StringComparison.Ordinal);
        Assert.Contains("up to date", second.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, handler.Requests);
        Assert.Equal(built, File.ReadAllBytes(Path.Combine(output, "test-ja.otf.br")));
        Assert.False(File.Exists(Path.Combine(output, "old.otf.br")));
        Assert.True(File.Exists(Path.Combine(output, "fonts.done")));
        using var font = new BrotliStream(new MemoryStream(built), CompressionMode.Decompress);
        using var decoded = new MemoryStream();
        font.CopyTo(decoded);
        using var face = SKTypeface.FromData(SKData.CreateCopy(decoded.ToArray()));
        Assert.Equal("Test CJK", face.FamilyName);
    }

    /// <summary>A failed download or a bad command line returns a nonzero code and a message MSBuild reports as an error.</summary>
    [Fact]
    public async Task FailuresReportAnErrorAndUsage()
    {
        var error = new StringWriter();
        using var offline = new HttpClient(new Handler(static () => throw new HttpRequestException("no network")));
        IReadOnlyList<FontOutput> outputs = [new("test-ja", "Test CJK", [Ja], Pinned())];

        var failed = await FontSubsetTool.Run(
            ["generate", "--cache", Path.Combine(folder, "cache"), "--out", Path.Combine(folder, "fonts"), "--strings", Table()],
            TextWriter.Null, error, outputs, offline);

        Assert.Equal(1, failed);
        Assert.Contains("error FONT001", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, await FontSubsetTool.Run([], TextWriter.Null, TextWriter.Null));
        Assert.Equal(2, await FontSubsetTool.Run(["generate"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(2, await FontSubsetTool.Run(["generate", "--cache"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(2, await FontSubsetTool.Run(["subset", "a", "b", "oops"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(1, await FontSubsetTool.Run(
            ["subset", Path.Combine(folder, "missing.otf"), Path.Combine(folder, "o.otf"), "--family", "X", "--locale", "ko"],
            TextWriter.Null, TextWriter.Null));
    }

    /// <summary>The one-off <c>subset</c> command cuts a font for a locale and can compress it.</summary>
    [Fact]
    public async Task SubsetCommandWritesTheFontAndItsCompressedForm()
    {
        var input = Path.Combine(folder, "in.otf");
        var target = Path.Combine(folder, "out.otf");
        await File.WriteAllBytesAsync(input, source, TestContext.Current.CancellationToken);
        var output = new StringWriter();

        var code = await FontSubsetTool.Run(
            ["subset", input, target, "--family", "One Off", "--locale", Ja, "--strings", Table(), "--brotli"], output,
            TextWriter.Null);

        Assert.Equal(0, code);
        Assert.Contains("not in the source", output.ToString(), StringComparison.Ordinal);
        Assert.True(new FileInfo(target + ".br").Length < new FileInfo(target).Length);
    }
}
