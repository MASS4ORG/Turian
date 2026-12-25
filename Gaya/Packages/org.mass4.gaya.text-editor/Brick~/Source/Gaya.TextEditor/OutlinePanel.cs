namespace Gaya.TextEditor;

/// <summary>Lists the symbols of the active text document as a tree; a click moves the editor to the symbol.</summary>
/// <param name="model">What the panel shows.</param>
public sealed class OutlinePanel(OutlineModel model) : IPanel
{
    /// <summary>The panel's id in the dock layout and the command that shows it.</summary>
    public const string PanelId = "gaya.text.outline";

    readonly List<TreeItem> rows = [];
    TreeViewState state = new() { DefaultExpandedDepth = 2 };
    IReadOnlyList<OutlineSymbol>? shown;
    TextWorkspaceDocument? shownDocument;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare();
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            if (model.State != OutlineState.Ready || model.Symbols.Count == 0)
            {
                return;
            }

            gui.TreeView(state, rows, OnClick, id: PanelId + "/tree");
        }
    }

    /// <summary>A letter that stands for what a symbol is, since the tree has no icon set of its own.</summary>
    internal static string Letter(string kind) => kind switch
    {
        "Class" => "C",
        "Interface" => "I",
        "Struct" => "S",
        "Enum" => "E",
        "EnumMember" or "Event" => "e",
        "Method" or "Constructor" => "M",
        "Function" => "f",
        "Property" => "P",
        "Field" => "F",
        "Constant" => "K",
        "Variable" => "v",
        "Namespace" or "Module" or "Package" => "N",
        "TypeParameter" => "T",
        "Operator" => "o",
        _ => "·",
    };

    void Prepare()
    {
        model.Update();
        if (!ReferenceEquals(shownDocument, model.Document))
        {
            shownDocument = model.Document;
            state = new TreeViewState { DefaultExpandedDepth = 2 };
            shown = null;
        }

        if (ReferenceEquals(shown, model.Symbols))
        {
            return;
        }

        shown = model.Symbols;
        rows.Clear();
        Flatten(model.Symbols, "outline", 0);
    }

    void Flatten(IReadOnlyList<OutlineSymbol> symbols, string parent, int depth)
    {
        for (var index = 0; index < symbols.Count; index++)
        {
            var symbol = symbols[index];
            var id = $"{parent}/{index}";
            var label = symbol.Detail.Length > 0 ? $"{symbol.Name}  {symbol.Detail}" : symbol.Name;
            var letter = Letter(symbol.Kind);
            rows.Add(new TreeItem(id, label, depth, symbol.Children.Count > 0,
                Icon: gui => gui.DrawText(letter, ThemeTokens.Current.Text(12f), ThemeTokens.Current.InkDim),
                Tag: symbol));
            Flatten(symbol.Children, id, depth + 1);
        }
    }

    void OnClick(TreeViewEvent click)
    {
        if (click.Button == MouseButton.Left && click.Item.Tag is OutlineSymbol symbol)
        {
            model.Reveal(symbol);
        }
    }
}
