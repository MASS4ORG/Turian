namespace Gaya.Ai.Api;

/// <summary>What is kept of one conversation.</summary>
sealed class SessionRecord
{
    public string Provider { get; set; } = "";
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string? Mode { get; set; }
    public List<ChatMessage> Messages { get; set; } = [];

    public void Apply(AgentChoices choices)
    {
        Model = choices.Model ?? Model;
        Effort = choices.Effort ?? Effort;
        Mode = choices.Mode ?? Mode;
    }
}

/// <summary>Conversations as one file each, readable only by the user.</summary>
sealed class ApiHistory(string folder)
{
    const UnixFileMode Own = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public SessionRecord? Load(string id)
    {
        try
        {
            // The id names a file, so only the form handed out is accepted.
            return Guid.TryParseExact(id, "N", out _)
                ? JsonSerializer.Deserialize<SessionRecord>(File.ReadAllText(File_(id)), AIJsonUtilities.DefaultOptions)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or NotSupportedException)
        {
            return null;
        }
    }

    public void Save(string id, SessionRecord record)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder, Own | UnixFileMode.UserExecute);
            options.UnixCreateMode = Own;
        }
        else
        {
            Directory.CreateDirectory(folder);
        }

        var temporary = $"{File_(id)}.tmp";
        using (var stream = new FileStream(temporary, options))
        {
            JsonSerializer.Serialize(stream, record, AIJsonUtilities.DefaultOptions);
        }

        File.Move(temporary, File_(id), overwrite: true);
    }

    string File_(string id) => Path.Combine(folder, $"{id}.json");
}
