namespace Gaya.Ai;

/// <summary>The choices an ACP agent offers for a session, as its configuration options and modes.</summary>
sealed class AcpConfig
{
    List<JsonObject> options = [];
    JsonObject? modes;

    public void Read(JsonNode? reply)
    {
        if (reply.At("configOptions") is JsonArray)
        {
            options =
            [
                .. reply.Items("configOptions").OfType<JsonObject>().Select(static o => o.DeepClone().AsObject()),
            ];
        }

        modes = reply.Obj("modes")?.DeepClone().AsObject() ?? modes;
    }

    public void SetCurrentMode(string mode)
    {
        if (modes is not null)
        {
            modes["currentModeId"] = mode;
        }

        if (Option("mode") is { } option)
        {
            option["currentValue"] = mode;
        }
    }

    public string? OptionId(string category) => Option(category).Str("id");

    public AgentChoices Current => new(Option("model").Str("currentValue"),
        Option("thought_level").Str("currentValue"),
        Option("mode").Str("currentValue") ?? modes.Str("currentModeId"));

    public AgentCatalog Catalog()
    {
        var current = Current;
        var efforts = Values("thought_level").Select(static value => value.Id).ToList();
        var models = Values("model").Select(value => new AgentModel(value.Id, value.Name, value.Description)
        {
            Efforts = efforts,
            DefaultEffort = current.Effort,
            IsDefault = value.Id == current.Model,
        }).ToList();
        var listed = Values("mode").Select(static value => new AgentMode(value.Id, value.Name, value.Description))
            .ToList();
        if (listed.Count == 0)
        {
            listed =
            [
                .. modes.Items("availableModes").Select(static mode => new AgentMode(mode.Text("id"),
                    mode.Str("name") ?? mode.Text("id"), mode.Str("description"))),
            ];
        }

        return new(models, listed, current.Mode);
    }

    JsonObject? Option(string category) =>
        options.Find(option => option.Str("category") == category)
        ?? options.Find(option => option.Str("id") == category);

    /// <summary>The values of a select option, whether listed flat or in groups.</summary>
    IEnumerable<(string Id, string Name, string? Description)> Values(string category) =>
        Option(category).Items("options")
            .SelectMany(static entry => entry.At("options") is JsonArray ? entry.Items("options") : [entry])
            .Where(static value => value.Str("value") is not null)
            .Select(static value => (value.Text("value"), value.Str("name") ?? value.Text("value"),
                value.Str("description")));
}
