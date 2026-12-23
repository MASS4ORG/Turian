namespace Gaya.TextEditor.Dap;

/// <summary>The box that picks which launch configuration starts debugging: a list of the available ones, the chosen one marked.
/// A click chooses and closes. It draws in the workbench overlay slot.</summary>
/// <param name="configurations">The configurations to pick from.</param>
public sealed class ConfigurationPicker(LaunchConfigurations configurations) : IChromeItem
{
    const string DialogId = "gaya.debug.picker";
    const float DialogWidth = 520f;
    const float ListHeight = 240f;

    readonly List<TreeItem> rows = [];
    readonly TreeViewState list = new();
    bool open;

    /// <summary>Whether the box is showing.</summary>
    public bool IsOpen => open;

    /// <summary>Shows the box and looks the suggestions up again.</summary>
    public void Open()
    {
        open = true;
        configurations.Refresh();
    }

    /// <summary>Closes the box without choosing.</summary>
    public void Close() => open = false;

    /// <summary>Chooses a configuration and closes the box.</summary>
    public void Choose(LaunchConfiguration configuration)
    {
        configurations.Select(configuration);
        open = false;
    }

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (!open)
        {
            return;
        }

        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare();
        }

        var showing = open;
        gui.Dialog(ref showing, "Select Launch Configuration", () => Body(gui), id: DialogId)
            .Width(ThemeTokens.Current.Scale(DialogWidth));
        if (!showing)
        {
            open = false;
        }
    }

    void Prepare()
    {
        rows.Clear();
        var chosen = configurations.Selected;
        foreach (var (configuration, index) in configurations.Available.Select(static (item, index) => (item, index)))
        {
            var mark = ReferenceEquals(configuration, chosen) ? "  (selected)" : string.Empty;
            rows.Add(new TreeItem($"{DialogId}/{index}", $"{configuration.Name}  [{configuration.Type}]{mark}", 0,
                Tag: configuration));
        }
    }

    void Body(Gui gui)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(theme.Scale(theme.Gap)).Enter())
        {
            if (rows.Count == 0)
            {
                gui.Label("No launch configuration is available. Open a project or add one in Run and Debug.",
                    id: DialogId + "/empty");
            }

            using (gui.Node(Size.Expand(), theme.Scale(ListHeight)).Enter())
            {
                gui.TreeView(list, rows, OnClick, id: DialogId + "/list");
            }
        }
    }

    void OnClick(TreeViewEvent click)
    {
        if (click.Button == MouseButton.Left && click.Item.Tag is LaunchConfiguration configuration)
        {
            Choose(configuration);
        }
    }
}
