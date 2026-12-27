namespace Gaya.Plugin.Turian;

/// <summary>
/// Draws per-extension external tool rules in Settings: extension, executable path with Browse, argument template,
/// and Add/Remove controls, updating the immutable <see cref="ExternalToolMappings"/> value on every edit.
/// </summary>
sealed class ExternalToolMappingsFieldEditor(
    IProgramPicker picker,
    IShellLocalization? localization = null) : ISettingsFieldEditor
{
    const float extensionWidth = 72f;
    const float toolWidth = 180f;
    const float argumentsWidth = 110f;
    const float inputPadding = 5f;

    static ThemeTokens Theme => ThemeTokens.Current;
    static float InputHeight => Theme.Scale(Theme.RowHeight + 4f);

    string T(string source) => localization?.T(source) ?? source;

    /// <inheritdoc />
    public void Draw(Gui gui, SettingsFieldContext field)
    {
        var mappings = field.Value as ExternalToolMappings ?? ExternalToolMappings.Empty;
        var rules = mappings.Rules;

        using (gui.Node(-1, -1, $"{field.Id}/rules").Direction(Axis.Vertical).Gap(4f).Enter())
        {
            for (var i = 0; i < rules.Count; i++)
            {
                DrawRuleRow(gui, field, rules, i);
            }

            if (gui.Button(T("Add File Type"), id: $"{field.Id}/add")
                    .Width(Theme.Scale(110f)).Height(Theme.Scale(Theme.RowHeight)).Clicked)
            {
                List<ExternalToolRule> updated = [.. rules, new ExternalToolRule(".png", string.Empty)];
                field.SetValue(new ExternalToolMappings(updated));
            }
        }
    }

    void DrawRuleRow(Gui gui, SettingsFieldContext field, IReadOnlyList<ExternalToolRule> rules, int index)
    {
        var rule = rules[index];
        var rowId = $"{field.Id}/r{index}";
        using (gui.Node(-1, InputHeight, rowId).Direction(Axis.Horizontal).Gap(4f).AlignContentY(0.5f).Enter())
        {
            var ext = rule.Extension;
            gui.TextInput(ref ext, placeholder: ".png", id: $"{rowId}/ext")
                .Width(Theme.Scale(extensionWidth)).Height(InputHeight).Padding(inputPadding);
            if (!string.Equals(ext, rule.Extension, StringComparison.Ordinal))
            {
                ReplaceAt(field, rules, index, rule with { Extension = ext });
            }

            var tool = rule.ToolPath;
            gui.TextInput(ref tool, placeholder: T("Tool path"), id: $"{rowId}/tool")
                .Width(Theme.Scale(toolWidth)).Height(InputHeight).Padding(inputPadding);
            if (!string.Equals(tool, rule.ToolPath, StringComparison.Ordinal))
            {
                ReplaceAt(field, rules, index, rule with { ToolPath = tool });
            }

            if (gui.Button(T("Browse…"), id: $"{rowId}/browse")
                    .Width(Theme.Scale(70f)).Height(Theme.Scale(Theme.RowHeight)).Clicked)
            {
                var capturedIndex = index;
                picker.Pick(T("Choose external tool"), path =>
                {
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        var current = field.Value as ExternalToolMappings ?? ExternalToolMappings.Empty;
                        if (capturedIndex < current.Rules.Count)
                        {
                            ReplaceAt(field, current.Rules, capturedIndex,
                                current.Rules[capturedIndex] with { ToolPath = path });
                        }
                    }
                });
            }

            var args = rule.Arguments;
            gui.TextInput(ref args, placeholder: CustomEditor.DefaultTemplate, id: $"{rowId}/args")
                .Width(Theme.Scale(argumentsWidth)).Height(InputHeight).Padding(inputPadding);
            if (!string.Equals(args, rule.Arguments, StringComparison.Ordinal))
            {
                ReplaceAt(field, rules, index, rule with { Arguments = args });
            }

            if (gui.Button(T("Remove"), id: $"{rowId}/remove")
                    .Width(Theme.Scale(64f)).Height(Theme.Scale(Theme.RowHeight)).Clicked)
            {
                var next = new List<ExternalToolRule>(rules.Count - 1);
                for (var j = 0; j < rules.Count; j++)
                {
                    if (j != index)
                    {
                        next.Add(rules[j]);
                    }
                }

                field.SetValue(new ExternalToolMappings(next));
            }
        }
    }

    static void ReplaceAt(SettingsFieldContext field, IReadOnlyList<ExternalToolRule> rules, int index,
        ExternalToolRule replacement)
    {
        var next = new List<ExternalToolRule>(rules);
        next[index] = replacement;
        field.SetValue(new ExternalToolMappings(next));
    }
}
