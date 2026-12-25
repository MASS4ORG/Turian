namespace Gaya.Ai;

/// <summary>Completes <c>@name</c> at the end of the message with files of the folder, and attaches the pick.</summary>
// shortcut: only the token at the end of the text is completed, follow the caret if people edit mid-message.
sealed class FileCompletion
{
    const int Shown = 8;

    Task<IReadOnlyList<string>?>? listing;
    string? folder;
    string? query;
    string? dismissed;

    public IReadOnlyList<string> Matches { get; private set; } = [];

    public int Selected { get; private set; }

    /// <summary>The text after the last <c>@</c> that starts a word, or null when there is none.</summary>
    public static string? Token(string text)
    {
        var at = text.LastIndexOf('@');
        return at >= 0 && (at == 0 || char.IsWhiteSpace(text[at - 1])) && !text.AsSpan(at).ContainsAny(' ', '\n')
            ? text[(at + 1)..]
            : null;
    }

    /// <summary>Follows the typed text; asks for the file list when a token starts.</summary>
    public void Update(Gui gui, ChatModel model, string text)
    {
        var token = Token(text);
        if (token is null || token == dismissed || model.Files is not { } files)
        {
            Clear(gui);
            return;
        }

        dismissed = null;
        var listing = Listing(gui, files, model.Folder);
        if (query == token || !listing.IsCompletedSuccessfully)
        {
            return;
        }

        query = token;
        Selected = 0;
        Matches = Rank(listing.Result ?? [], folder ?? model.Folder, token);
        gui.RequestFrame();
    }

    // The files of the folder, asked for once per token.
    Task<IReadOnlyList<string>?> Listing(Gui gui, IWorkspaceFiles files, string current)
    {
        if (listing is null || folder != current)
        {
            folder = current;
            query = null;
            listing = files.ListAsync(folder, CancellationToken.None);
            _ = listing.ContinueWith(_ => gui.RequestFrame(), TaskScheduler.Default);
        }

        return listing;
    }

    public static IReadOnlyList<string> Rank(IReadOnlyList<string> files, string folder, string token) =>
    [
        .. files.Where(f => Path.GetRelativePath(folder, f).Contains(token, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => Path.GetFileName(f).StartsWith(token, StringComparison.OrdinalIgnoreCase))
            .ThenBy(static f => f.Length)
            .Take(Shown),
    ];

    /// <summary>Attaches a match and returns the text without its token.</summary>
    public string Accept(ChatModel model, string text, int index)
    {
        model.Attach(Matches[index]);
        Forget();
        return text[..text.LastIndexOf('@')];
    }

    /// <summary>Arrows choose, Enter or Tab accept, Escape closes; only while there are matches.</summary>
    public bool Keys(Gui gui, TextEditState state, ChatModel model)
    {
        if (!Offering(state.Text))
        {
            return false;
        }

        var input = gui.Input;
        if (input.IsKeyPressed(KeyboardKey.Up) || input.IsKeyPressed(KeyboardKey.Down))
        {
            Move(input.IsKeyPressed(KeyboardKey.Up) ? -1 : 1);
        }
        else if (!Composer.Command(input)
                 && (input.IsKeyPressed(KeyboardKey.Tab) || input.IsKeyPressed(KeyboardKey.Enter)))
        {
            Take(state, model);
        }
        else if (input.IsKeyPressed(KeyboardKey.Escape))
        {
            dismissed = Token(state.Text);
            Forget();
        }
        else
        {
            return false;
        }

        gui.RequestFrame();
        return true;
    }

    bool Offering(string text) => Matches.Count > 0 && Token(text) is not null;

    // Wraps at both ends.
    void Move(int step) => Selected = (Selected + step + Matches.Count) % Matches.Count;

    // Attaches the selected match and removes its token from the editor.
    void Take(TextEditState state, ChatModel model)
    {
        var at = state.Text.LastIndexOf('@');
        Accept(model, state.Text, Selected);
        state.MoveTo(at, extend: false);
        state.MoveTo(state.Text.Length, extend: true);
        state.Insert(string.Empty);
    }

    void Clear(Gui gui)
    {
        if (Matches.Count > 0)
        {
            gui.RequestFrame();
        }

        Forget();
    }

    void Forget() => (Matches, Selected, listing, query) = ([], 0, null, null);
}
