namespace Gaya.Host;

/// <summary>The command palette: every command that can run now, narrowed by the words typed.</summary>
public sealed partial class Workbench
{
    readonly PickerBox palette = new("gaya.shell.palette");
    IReadOnlyList<(string Id, string Title)> paletteCommands = [];
    IReadOnlyList<TreeItem> paletteRows = [];
    string? paletteQuery;

    /// <summary>Opens the command palette, or closes it when it is already open.</summary>
    public void ToggleCommandPalette()
    {
        paletteQuery = null;
        paletteCommands = [];
        app.Services.GetService<GoToFile>()?.Close();
        palette.Toggle();
    }

    void CommandPalette(Gui gui)
    {
        // Go to File opened over the palette takes its place.
        if (app.Services.GetService<GoToFile>() is { IsOpen: true })
        {
            palette.Close();
        }

        palette.Render(gui, T(L("Command Palette")), T(L("Type a command")), PaletteRows,
            row => ExecuteCommand((string)row.Tag!));
    }

    IReadOnlyList<TreeItem> PaletteRows(string query)
    {
        if (string.Equals(query, paletteQuery, StringComparison.Ordinal))
        {
            return paletteRows;
        }

        if (paletteQuery is null)
        {
            paletteCommands = [.. app.Commands.All.Where(command => CanExecuteCommand(command.Id))
                .Select(command => (command.Id, TitleText(command.Title)))];
        }

        paletteQuery = query;
        paletteRows = [.. CommandFilter.Match(paletteCommands, query, static command => command.Title)
            .Select(command => new TreeItem("gaya.shell.palette/" + command.Id, command.Title, 0, Tag: command.Id,
                Detail: app.Shortcuts.DisplayFor(command.Id)))];
        return paletteRows;
    }
}
