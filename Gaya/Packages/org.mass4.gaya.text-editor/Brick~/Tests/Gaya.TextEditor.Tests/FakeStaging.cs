namespace Gaya.TextEditor.Tests;

/// <summary>A staging area that holds one file, or fails.</summary>
public sealed class FakeStaging : IStagedFiles
{
    public string? Text { get; set; }

    /// <summary>Takes the content that is staged.</summary>
    public Action<string?>? Written { get; set; }

    public Task<byte[]?> ReadStagedAsync(string path, CancellationToken cancellation) =>
        Task.FromResult(Text is null ? null : Encoding.UTF8.GetBytes(Text));

    public Task WriteStagedAsync(string path, byte[]? content, CancellationToken cancellation)
    {
        Written?.Invoke(content is null ? null : Encoding.UTF8.GetString(content));
        return Task.CompletedTask;
    }
}
