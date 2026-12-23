using System.Runtime.CompilerServices;

namespace Gaya.TextEditor;

/// <summary>Installs the bundled fallback once per font registry and applies the user's code font choice.</summary>
static class CodeFont
{
    const string Family = "Gaya JetBrains Mono";
    static readonly ConditionalWeakTable<FontRegistry, State> Registries = new();

    /// <summary>Initializes the code role without changing the UI role or replacing an existing font pack.</summary>
    public static void Apply(FontRegistry fonts, string? preference)
    {
        var state = Registries.GetValue(fonts, static registry => new State(registry));
        var selected = string.IsNullOrWhiteSpace(preference) ? string.Empty : preference.Trim();
        if (selected == state.Selection)
        {
            return;
        }

        if (selected.Length > 0)
        {
            ApplySelection(fonts, state, selected);
        }
        else if (state.Original is { } original && state.Selection is not null)
        {
            fonts.SetRole(FontRole.Code, original);
        }
        else if (state.Original is null)
        {
            fonts.SetRole(FontRole.Code, Family);
        }

        state.Selection = selected;
    }

    static void ApplySelection(FontRegistry fonts, State state, string selected)
    {
        if (state.Selection is null or "")
        {
            state.Original = fonts.ResolveRole(FontRole.Code);
        }
        fonts.SetRole(FontRole.Code, selected);
    }

    sealed class State
    {
        public State(FontRegistry fonts)
        {
            Original = fonts.ResolveRole(FontRole.Code);
            using var stream = typeof(CodeFont).Assembly.GetManifestResourceStream(
                "Gaya.TextEditor.Fonts.JetBrainsMono-Regular.ttf")
                ?? throw new InvalidOperationException("The bundled code font is missing.");
            fonts.RegisterStream(Family, stream);
        }

        public Font? Original { get; set; }
        public string? Selection { get; set; }
    }
}
