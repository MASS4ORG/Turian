using System.Security.Cryptography;
using System.Text.Json.Serialization;
using NuGet.Versioning;

namespace Build;

/// <summary>The signed channel manifest. The wire format is pinned by the v1 fixture.</summary>
sealed record UpdateManifest(int SchemaVersion, string Channel, string Version, string ReleasedAt,
    string MinVersion, string ReleaseNotesUrl, SortedDictionary<string, UpdateArtifact> Artifacts)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static UpdateManifest Create(string channel, string version, DateTimeOffset releasedAt, string minVersion,
        string notesUrl, Uri downloadUrl, string directory, string product, IEnumerable<string> rids)
    {
        if (channel is not ("stable" or "beta"))
        {
            throw new ArgumentException("The update channel must be stable or beta.", nameof(channel));
        }

        var release = SemanticVersion.Parse(version);
        if (VersionComparer.VersionRelease.Compare(SemanticVersion.Parse(minVersion), release) > 0)
        {
            throw new ArgumentException("The minimum version exceeds the release version.", nameof(minVersion));
        }

        var artifacts = new SortedDictionary<string, UpdateArtifact>(StringComparer.Ordinal);
        foreach (var rid in rids)
        {
            if (!Regex.IsMatch(rid, "^[a-z0-9]+(-[a-z0-9]+)+$", RegexOptions.CultureInvariant))
            {
                throw new ArgumentException($"Invalid update RID: {rid}", nameof(rids));
            }

            var name = $"{product}-{version}-{rid}.zip";
            using var zip = File.OpenRead(Path.Combine(directory, name));
            var url = new Uri(downloadUrl, name).AbsoluteUri;
            artifacts.Add(rid, new UpdateArtifact(url, zip.Length, Digest(zip)));
        }

        if (artifacts.Count == 0)
        {
            throw new ArgumentException("Specify at least one update RID.", nameof(rids));
        }

        return new UpdateManifest(1, channel, version, releasedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",
            CultureInfo.InvariantCulture), minVersion, notesUrl, artifacts);
    }

    internal void Write(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Json) + "\n");

    internal static UpdateManifest Read(string path)
    {
        var manifest = JsonSerializer.Deserialize<UpdateManifest>(File.ReadAllBytes(path), Json);
        return manifest is { SchemaVersion: 1 } ? manifest : throw new FormatException("Expected update manifest v1.");
    }

    internal static string Digest(Stream stream) => Convert.ToHexStringLower(SHA256.HashData(stream));
}

/// <summary>Metadata for one portable update archive.</summary>
sealed record UpdateArtifact(string Url, long Size, string Sha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Signature = null);
