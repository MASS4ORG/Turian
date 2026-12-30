using System.Net;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Build;

/// <summary>Uses GitHub draft releases as the staging area for signed update assets.</summary>
sealed class GitHubUpdateStore : IUpdateReleaseStore
{
    const string JsonMediaType = "application/vnd.github+json";
    readonly HttpClient http;
    readonly string repositoryUrl;
    readonly string releases;
    readonly string uploadBase;

    internal GitHubUpdateStore(HttpClient http, string repository, string token)
    {
        this.http = http;
        repositoryUrl = $"https://api.github.com/repos/{repository}";
        releases = $"{repositoryUrl}/releases";
        uploadBase = $"https://uploads.github.com/repos/{repository}/releases";
        http.DefaultRequestHeaders.Authorization = new("Bearer", token);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Turian-NUKE-Build");
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        http.DefaultRequestHeaders.Accept.ParseAdd(JsonMediaType);
    }

    internal async Task VerifyTag(string tag, string commit)
    {
        using var response = await http.GetAsync($"{repositoryUrl}/commits/{Uri.EscapeDataString($"tags/{tag}")}");
        using var document = await ReadJson(response);
        if (document.RootElement.GetProperty("sha").GetString() != commit)
        {
            throw new InvalidOperationException($"GitHub's {tag} does not point at the checked-out commit.");
        }
    }

    /// <inheritdoc />
    public async Task<StagedRelease> Find(string tag)
    {
        // The list endpoint includes drafts for an authenticated collaborator.
        const int pageSize = 100;
        for (var page = 1; ; page++)
        {
            using var response = await http.GetAsync($"{releases}?per_page={pageSize}&page={page}");
            using var document = await ReadJson(response);
            foreach (var release in document.RootElement.EnumerateArray())
            {
                if (release.GetProperty("tag_name").GetString() == tag)
                {
                    return ReadRelease(release);
                }
            }

            if (document.RootElement.GetArrayLength() < pageSize)
            {
                return null;
            }
        }
    }

    /// <inheritdoc />
    public async Task<StagedRelease> Latest()
    {
        using var response = await http.GetAsync($"{releases}/latest");
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        using var document = await ReadJson(response);
        return ReadRelease(document.RootElement);
    }

    /// <inheritdoc />
    public async Task<StagedRelease> CreateDraft(string tag, string notes, bool prerelease)
    {
        using var response = await http.PostAsJsonAsync(releases,
            new { tag_name = tag, name = tag, body = notes, draft = true, prerelease, make_latest = "false" });
        using var document = await ReadJson(response);
        return ReadRelease(document.RootElement);
    }

    /// <inheritdoc />
    public async Task<StagedAsset> Upload(long releaseId, string name, string source)
    {
        using var content = new StreamContent(File.OpenRead(source));
        content.Headers.ContentType = new(Path.GetExtension(name) switch
        {
            ".zip" => "application/zip",
            ".deb" => "application/vnd.debian.binary-package",
            ".exe" => "application/vnd.microsoft.portable-executable",
            ".json" => "application/json",
            _ => "text/plain",
        });
        using var response = await http.PostAsync($"{uploadBase}/{releaseId}/assets?name={Uri.EscapeDataString(name)}", content);
        using var document = await ReadJson(response);
        return ReadAsset(document.RootElement);
    }

    /// <inheritdoc />
    public async Task Download(long assetId, string destination)
    {
        using var timeout = new CancellationTokenSource(http.Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{releases}/assets/{assetId}");
        request.Headers.Accept.ParseAdd("application/octet-stream");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        using var file = File.Create(destination);
        await response.Content.CopyToAsync(file, timeout.Token);
    }

    /// <inheritdoc />
    public async Task RemoveDraftAsset(long releaseId, long assetId)
    {
        using var response = await http.GetAsync($"{releases}/{releaseId}");
        using var document = await ReadJson(response);
        var release = ReadRelease(document.RootElement);
        if (!release.Draft || release.Assets.All(asset => asset.Id != assetId))
        {
            throw new InvalidOperationException("The asset can only be removed from its draft release.");
        }

        using var deletion = await http.DeleteAsync($"{releases}/assets/{assetId}");
        deletion.EnsureSuccessStatusCode();
    }

    /// <inheritdoc />
    public async Task PublishDraft(long releaseId, bool prerelease)
    {
        using var response = await http.PatchAsJsonAsync($"{releases}/{releaseId}",
            new { draft = false, prerelease, make_latest = prerelease ? "false" : "true" });
        response.EnsureSuccessStatusCode();
        Log.Information("Published GitHub release {ReleaseId}", releaseId);
    }

    static async Task<JsonDocument> ReadJson(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonDocument.ParseAsync(stream);
    }

    static StagedRelease ReadRelease(JsonElement release) => new(release.GetProperty("id").GetInt64(),
        release.GetProperty("tag_name").GetString(), release.GetProperty("draft").GetBoolean(),
        release.GetProperty("prerelease").GetBoolean(), release.GetProperty("assets").EnumerateArray().Select(ReadAsset).ToArray());

    static StagedAsset ReadAsset(JsonElement asset) => new(asset.GetProperty("id").GetInt64(),
        asset.GetProperty("name").GetString(), asset.GetProperty("state").GetString());
}
