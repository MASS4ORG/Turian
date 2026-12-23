namespace Gaya.Ai.Api;

/// <summary>What the tools need from the conversation that runs them.</summary>
interface IToolGate
{
    string Mode { get; }
    void Show(ToolCall call);
    Task<bool> ApproveAsync(string toolCallId, string title, string detail, CancellationToken cancellation);
}

/// <summary>The tools a model works on the folder with. Every write and command goes through the gate.</summary>
sealed partial class ApiTools(ToolPaths paths, IToolGate gate, ApiHost host)
{
    public const string Ask = "ask";

    public TimeSpan CommandLimit { get; set; } = TimeSpan.FromMinutes(2);

    public IList<AITool> All =>
    [
        AIFunctionFactory.Create(ReadFileAsync, "read_file", "Reads a text file."),
        AIFunctionFactory.Create(WriteFileAsync, "write_file", "Creates a file or replaces all its text."),
        AIFunctionFactory.Create(EditFileAsync, "edit_file", "Replaces one exact, unique piece of a file."),
        AIFunctionFactory.Create(ListFilesAsync, "list_files", "Lists the files under a folder."),
        AIFunctionFactory.Create(SearchTextAsync, "search_text", "Finds lines that match a regular expression."),
        AIFunctionFactory.Create(RunCommandAsync, "run_command", "Runs a shell command in the working folder."),
    ];

    /// <summary>One call: announced, consented to when needed, run, and reported.</summary>
    async Task<string> CallAsync(ToolCall call, string? consent, string detail, bool changes,
        Func<Task<(bool Ok, string Output)>> body, CancellationToken cancellation)
    {
        if (changes && gate.Mode == "plan")
        {
            return Finish(false, "Refused: plan mode only reads. Describe the change instead.");
        }

        gate.Show(call);
        try
        {
            if (consent is not null)
            {
                if (!await gate.ApproveAsync(call.Id, consent, Visible(detail), cancellation).ConfigureAwait(false))
                {
                    return Finish(false, "The user refused this.");
                }
            }

            var (ok, output) = await body().ConfigureAwait(false);
            return Finish(ok, output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or InvalidOperationException or RegexMatchTimeoutException
                                       or System.ComponentModel.Win32Exception)
        {
            return Finish(false, $"Error: {ex.Message}");
        }

        string Finish(bool ok, string output)
        {
            foreach (var variable in host.KeyVariables)
            {
                output = ApiErrors.Redact(output, host.Environment(variable));
            }

            gate.Show(call with { Status = ok ? ToolStatus.Completed : ToolStatus.Failed, Output = output });
            return output;
        }
    }

    static ToolCall Call(string title, ToolKind kind, params string[] files) =>
        new(FunctionInvokingChatClient.CurrentContext?.CallContent.CallId ?? Guid.NewGuid().ToString("N"), title,
            kind, ToolStatus.Running)
        { Files = files };

    /// <summary>The question to ask before touching a path, or null when none is needed.</summary>
    string? Consent(string verb, string real, bool changes)
    {
        if (!paths.IsInside(real))
        {
            return $"{verb} OUTSIDE the working folder: {real}";
        }

        if (ToolPaths.IsSecret(real))
        {
            return $"{verb} a file that likely holds secrets: {real}";
        }

        if (!changes)
        {
            return null;
        }

        return gate.Mode != "edit" || paths.IsProtected(real) ? $"{verb} {real}" : null;
    }

    /// <summary>Control characters are shown, so a request cannot hide part of itself.</summary>
    static string Visible(string text) => string.Concat(text.Select(static c =>
        char.IsControl(c) && c is not ('\n' or '\t') ? $"\\x{(int)c:x2}" : c.ToString()));
}
