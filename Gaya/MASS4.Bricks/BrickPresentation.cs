using System.IO.Compression;

namespace MASS4.Bricks;

/// <summary>What an archive holds of a brick's presentation.</summary>
/// <param name="Manifest">The brick's manifest.</param>
/// <param name="Readme">The README text; null when the brick has none.</param>
/// <param name="Images">Image path, as the manifest writes it → the image bytes; screenshots and posters.</param>
public sealed record BrickPresentationContent(
    PackageManifest Manifest, string? Readme, IReadOnlyDictionary<string, byte[]> Images);

/// <summary>
/// The rules for a brick's presentation and a reader that takes it out of a <c>.brick</c> file without extracting
/// the rest. Videos are <c>https</c> links; the files are PNG, JPEG or WebP images and one Markdown README.
/// </summary>
public static class BrickPresentation
{
    /// <summary>The largest README, in bytes.</summary>
    public const long MaxReadmeBytes = 256 * 1024;

    /// <summary>The largest image, in bytes.</summary>
    public const long MaxImageBytes = 2 * 1024 * 1024;

    /// <summary>The most images, with posters counted as images.</summary>
    public const int MaxImages = 8;

    /// <summary>The most bytes all files of the presentation folder may use together.</summary>
    public const long MaxTotalBytes = 10 * 1024 * 1024;

    /// <summary>Finds what breaks the presentation rules in a brick folder.</summary>
    /// <param name="packageRoot">The brick folder.</param>
    /// <param name="manifest">The brick's manifest.</param>
    /// <returns>
    /// One line per problem, naming the file or URL and the limit; empty when the brick is sound or has no
    /// presentation.
    /// </returns>
    public static IReadOnlyList<string> Check(string packageRoot, PackageManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Presentation is not { } presentation)
        {
            return [];
        }

        var issues = new List<string>();
        var folder = BrickLayout.PathOf(packageRoot, manifest, BrickLayout.Presentation);
        CheckReadme(RootReadme(packageRoot, manifest) ?? Path.Combine(folder, PackagePresentation.DefaultReadme),
            folder, presentation, issues);

        var images = Images(presentation);
        if (images.Count > MaxImages)
        {
            issues.Add($"Presentation lists {images.Count} images, posters included; the limit is {MaxImages}.");
        }

        foreach (var image in images)
        {
            CheckImage(folder, image, issues);
        }

        CheckVideos(presentation, issues);
        CheckTotalSize(packageRoot, folder, issues);
        return issues;
    }

    static void CheckVideos(PackagePresentation presentation, List<string> issues)
    {
        foreach (var video in presentation.Videos ?? [])
        {
            if (!Uri.TryCreate(video.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                issues.Add($"Presentation video '{video.Url}' must be an https link.");
            }
        }
    }

    static void CheckTotalSize(string packageRoot, string folder, List<string> issues)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        var total = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Sum(static f => new FileInfo(f).Length);
        if (total > MaxTotalBytes)
        {
            var name = Path.GetRelativePath(packageRoot, folder).Replace('\\', '/');
            issues.Add($"Presentation files in {name} use {total} bytes; the limit is {MaxTotalBytes} bytes in total.");
        }
    }

    /// <summary>
    /// Reads the manifest, README and images of a <c>.brick</c> file without extracting other entries.
    /// </summary>
    /// <param name="archivePath">The <c>.brick</c> file.</param>
    /// <param name="reservedCategoryPrefixes">Category prefixes the manifest may use without depending on them.</param>
    /// <returns>The manifest and the presentation files it declares that the archive holds.</returns>
    /// <exception cref="PackageException">The file is not a brick, or an entry is larger than its limit.</exception>
    public static BrickPresentationContent Read(
        string archivePath, IReadOnlyCollection<string>? reservedCategoryPrefixes = null)
    {
        var manifest = BrickArchive.ReadManifest(archivePath, reservedCategoryPrefixes);
        if (manifest.Presentation is not { } presentation)
        {
            return new BrickPresentationContent(manifest, null, new Dictionary<string, byte[]>());
        }

        var folder = BrickLayout.RelativePathOf(manifest, BrickLayout.Presentation).TrimEnd('/');
        try
        {
            using var zip = ZipFile.OpenRead(archivePath);
            string? readme = null;
            if (zip.GetEntry($"{folder}/{presentation.Readme ?? PackagePresentation.DefaultReadme}") is { } readmeEntry)
            {
                readme = Encoding.UTF8.GetString(ReadEntry(archivePath, readmeEntry, MaxReadmeBytes));
            }

            var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var image in Images(presentation).Where(i => !images.ContainsKey(i)))
            {
                if (zip.GetEntry($"{folder}/{image}") is { } entry)
                {
                    images[image] = ReadEntry(archivePath, entry, MaxImageBytes);
                }
            }

            return new BrickPresentationContent(manifest, readme, images);
        }
        catch (InvalidDataException ex)
        {
            throw new PackageException($"{archivePath} is not a valid {BrickArchive.Extension} file: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// The brick's root <c>README.md</c> when it stands in for the presentation README: the manifest has a
    /// presentation, declares no <c>readme</c> and the presentation folder holds none.
    /// </summary>
    /// <param name="packageRoot">The brick folder.</param>
    /// <param name="manifest">The brick's manifest.</param>
    /// <returns>The file's path, or null when the fallback does not apply or the file is absent.</returns>
    public static string? RootReadme(string packageRoot, PackageManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var root = Path.Combine(packageRoot, PackagePresentation.DefaultReadme);
        return manifest.Presentation is { Readme: null } && File.Exists(root)
               && !File.Exists(Path.Combine(BrickLayout.PathOf(packageRoot, manifest, BrickLayout.Presentation),
                   PackagePresentation.DefaultReadme))
            ? root
            : null;
    }

    static List<string> Images(PackagePresentation presentation) =>
    [
        .. (presentation.Images ?? []).Select(static i => i.Path),
        .. (presentation.Videos ?? []).Where(static v => v.Poster is not null).Select(static v => v.Poster!),
    ];

    static byte[] ReadEntry(string archivePath, ZipArchiveEntry entry, long limit)
    {
        if (entry.Length > limit)
        {
            throw new PackageException(
                $"{archivePath}!{entry.FullName} is {entry.Length} bytes; the limit is {limit} bytes.");
        }

        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > limit)
            {
                throw new PackageException($"{archivePath}!{entry.FullName} is larger than {limit} bytes, the limit.");
            }
        }

        return buffer.ToArray();
    }

    static void CheckReadme(string fallback, string folder, PackagePresentation presentation, List<string> issues)
    {
        var name = presentation.Readme ?? PackagePresentation.DefaultReadme;
        if (!IsSafe(name))
        {
            issues.Add($"Presentation readme '{name}' must be a relative path using '/', without '..'.");
            return;
        }

        var file = presentation.Readme is null
            ? fallback
            : Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(file))
        {
            if (presentation.Readme is not null)
            {
                issues.Add($"Presentation readme '{name}' is missing from {folder}.");
            }
        }
        else if (new FileInfo(file).Length is var size && size > MaxReadmeBytes)
        {
            issues.Add($"Presentation readme '{name}' is {size} bytes; the limit is {MaxReadmeBytes} bytes.");
        }
    }

    static void CheckImage(string folder, string image, List<string> issues)
    {
        if (!IsSafe(image))
        {
            issues.Add($"Presentation image '{image}' must be a relative path using '/', without '..'.");
            return;
        }

        var file = Path.Combine(folder, image.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(file))
        {
            issues.Add($"Presentation image '{image}' is missing from {folder}.");
            return;
        }

        var size = new FileInfo(file).Length;
        if (size > MaxImageBytes)
        {
            issues.Add($"Presentation image '{image}' is {size} bytes; the limit is {MaxImageBytes} bytes.");
        }

        Span<byte> head = stackalloc byte[12];
        using var stream = File.OpenRead(file);
        if (!IsImage(head[..stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)]))
        {
            issues.Add($"Presentation image '{image}' is not PNG, JPEG or WebP; the limit is those three formats.");
        }
    }

    static bool IsSafe(string path) =>
        path.Length > 0 && !path.Contains('\\', StringComparison.Ordinal) && !Path.IsPathRooted(path)
        && path.Split('/').All(static s => s is not ("" or "." or ".."));

    // Signatures only: PNG 89 'PNG' CR LF 1A LF, JPEG FF D8 FF, WebP 'RIFF' size 'WEBP'.
    static bool IsImage(ReadOnlySpan<byte> head) =>
        head.StartsWith(PngSignature)
        || head.StartsWith(JpegSignature)
        || head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8);

    static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    static ReadOnlySpan<byte> JpegSignature => [0xFF, 0xD8, 0xFF];
}
