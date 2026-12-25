namespace Gaya.Ai;

/// <summary>What the user pays for a model, in US dollars per million tokens.</summary>
public sealed record ModelPrice
{
    /// <summary>The model's id.</summary>
    public string Model { get; init; } = "";

    /// <summary>Price of input tokens.</summary>
    public decimal Input { get; init; }

    /// <summary>Price of input tokens read from a cache; null charges them as input.</summary>
    public decimal? CachedInput { get; init; }

    /// <summary>Price of output tokens.</summary>
    public decimal Output { get; init; }
}

/// <summary>
/// How the user set up one provider. Immutable, since agents read it on background threads; an edit goes through
/// <see cref="AiSettings.Change"/>.
/// </summary>
public sealed record AgentOptions
{
    /// <summary>The program's path; empty to look for it.</summary>
    public string Program { get; init; } = "";

    /// <summary>The folder with the agent's own configuration and sign-in; empty for its usual one.</summary>
    public string Home { get; init; } = "";

    /// <summary>Arguments added to the program's command line.</summary>
    public string Arguments { get; init; } = "";

    /// <summary>Environment variables of the program, kept as plain text.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Models the user does not want to see.</summary>
    public IReadOnlyList<string> HiddenModels { get; init; } = [];

    /// <summary>Ids of models the provider does not list but accepts.</summary>
    public IReadOnlyList<string> CustomModels { get; init; } = [];

    /// <summary>What models cost, for APIs that do not report it.</summary>
    public IReadOnlyList<ModelPrice> Prices { get; init; } = [];

    /// <summary>The variables the program gets, with the configuration folder under the agent's name for it.</summary>
    /// <param name="providerId">The provider the options belong to.</param>
    public IReadOnlyDictionary<string, string> Variables(string providerId)
    {
        var variables = new Dictionary<string, string>(Environment);
        if (Home.Length > 0 && AgentProviders.HomeVariable(providerId) is { } name)
        {
            variables[name] = ProgramLocator.Expand(Home);
        }

        return variables;
    }

    /// <summary>The computer as the provider with these options sees it.</summary>
    internal AgentHost Apply(string providerId, AgentHost host)
    {
        var program = ProgramLocator.Expand(Program);
        var arguments = ProgramLocator.Split(Arguments);
        var variables = Variables(providerId);
        return new()
        {
            Time = host.Time,
            Variable = name => variables.GetValueOrDefault(name) ?? host.Variable(name),
            Find = name => program.Length > 0 ? ProgramLocator.Find(name, program) : host.Find(name),
            Start = launch => host.Start(launch with
            {
                Arguments = [.. launch.Arguments, .. arguments],
                Environment = variables.Count > 0 ? variables : launch.Environment,
            }),
        };
    }
}
