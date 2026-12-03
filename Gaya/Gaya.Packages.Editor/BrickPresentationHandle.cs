namespace Gaya.Packages.Editor;

/// <summary>
/// One selected brick's presentation as the inspector draws it: what the manifest declares, the files once they have
/// loaded in the background, and the decoded images. The files never block drawing; until they arrive the handle
/// reports <see cref="Media"/> as null.
/// </summary>
/// <param name="declared">What the manifest declares, or null when only a README was found.</param>
public sealed class BrickPresentationHandle(PackagePresentation? declared)
{
    readonly Dictionary<string, Bitmap?> bitmaps = new(StringComparer.Ordinal);

    /// <summary>The screenshots, the cover first.</summary>
    public IReadOnlyList<PresentationImage> Images => (Media?.Declared ?? declared)?.Images ?? [];

    /// <summary>The video links.</summary>
    public IReadOnlyList<PresentationVideo> Videos => (Media?.Declared ?? declared)?.Videos ?? [];

    /// <summary>The files, or null while they load or when no source had any.</summary>
    public BrickMedia? Media { get; private set; }

    /// <summary>Whether the files are still loading.</summary>
    public bool Loading { get; private set; } = true;

    /// <summary>The path of the screenshot enlarged in the overlay, or null.</summary>
    public string? Enlarged { get; set; }

    /// <summary>Starts reading the files; the handle updates itself when they arrive.</summary>
    /// <param name="load">Reads the files.</param>
    public void Start(Func<Task<BrickMedia?>> load) => _ = Task.Run(async () =>
    {
        try
        {
            Media = await load().ConfigureAwait(false);
        }
        finally
        {
            Loading = false;
        }
    });

    /// <summary>The decoded image at a path, or null when it is missing or cannot be decoded; decoded once.</summary>
    /// <param name="path">The image path, as the manifest or README writes it.</param>
    /// <returns>The bitmap, or null to draw a placeholder.</returns>
    public Bitmap? ImageAt(string path)
    {
        if (!bitmaps.TryGetValue(path, out var bitmap))
        {
            bitmap = Media is { } media && media.Images.TryGetValue(path, out var bytes) ? Decode(bytes) : null;
            if (Media is not null)
            {
                bitmaps[path] = bitmap;
            }
        }

        return bitmap;
    }

    static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            return Bitmap.FromEncoded(bytes);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
        {
            return null;
        }
    }
}
