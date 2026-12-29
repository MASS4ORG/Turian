namespace Gaya.Plugin.Turian;

sealed partial class AssetPackagesPanel
{
    void Banners(Gui gui)
    {
        if (model is not null)
        {
            for (var i = 0; i < model.Problems.Count; i++)
            {
                Problem(gui, model.Problems[i], i);
            }
        }

        if (notice is { } message)
        {
            gui.DrawText(message, Theme.Text(11f), Theme.Warning, centerInRect: false,
                wrapWidth: TextLayoutOptions.FillWidth);
        }
    }

    void Problem(Gui gui, AssetPackageProblem problem, int index)
    {
        using (gui.Node(-1, -1, $"assetPackages/problem{index}").ExpandWidth().Direction(Axis.Horizontal).Gap(8f)
                   .Padding(8f, 6f).AlignContentY(0.5f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                var error = Theme.Error;
                gui.DrawBackgroundRect(GuiColor.FromArgb(48, error.R, error.G, error.B), 4f);
            }

            using (gui.Node().ExpandWidth().Enter())
            {
                gui.DrawText(Message(problem), Theme.Text(12f), Theme.Ink, centerInRect: false,
                    wrapWidth: TextLayoutOptions.FillWidth);
            }

            var label = problem.Kind switch
            {
                AssetPackageProblemKind.LeftOutButNeeded => problem.Ids.Count == 1
                    ? T("Include it again")
                    : T("Include them again"),
                AssetPackageProblemKind.AssignedButGone => T("Remove from package"),
                AssetPackageProblemKind.Unpackable when problem.Users.Count > 0 => T("Show in Assets"),
                _ => null,
            };
            if (label is not null && gui.Button(label, id: $"assetPackages/problem{index}/fix").Clicked)
            {
                pending = () => Fix(problem);
            }
        }
    }

    void Fix(AssetPackageProblem problem)
    {
        switch (problem.Kind)
        {
            case AssetPackageProblemKind.LeftOutButNeeded:
                IncludeAgain(problem.Ids);
                break;
            case AssetPackageProblemKind.AssignedButGone:
                Edit("Remove from Package", policy => policy.MakeAutomatic(problem.Ids));
                break;
            default:
                ShowInAssets(problem.Users[0]);
                break;
        }
    }

    string Message(AssetPackageProblem problem) => problem.Kind switch
    {
        AssetPackageProblemKind.LeftOutButNeeded => problem.Users.Count > 0
            ? text.T("The build fails: {0} is left out, but {1} needs it.", Names(problem.Ids), Names(problem.Users))
            : text.T("The build fails: {0} is left out, but a package still asks for it.", Names(problem.Ids)),
        AssetPackageProblemKind.AssignedButGone => text.T(
            "The build fails: a package lists {0}, which cannot be packaged.", Names(problem.Ids)),
        AssetPackageProblemKind.Unpackable => text.T("The build fails: {0} needs {1}, which cannot be packaged.",
            problem.Users.Count > 0 ? Names(problem.Users) : T("a package"), Names(problem.Ids)),
        _ => text.T("The packages cannot be planned: {0}", problem.Message),
    };

    // Paths, never ids: what is gone has no path left.
    string Names(IReadOnlyList<Guid> ids)
    {
        var names = ids.Select(id => model!.Files.TryGetValue(model.FileOf(id), out var file) ? file.Path : null)
            .OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();
        var unknown = ids.Count(id => !model!.Files.ContainsKey(model.FileOf(id)));
        if (unknown > 0)
        {
            names.Add(text.T("{0, plural, one {a deleted asset} other {# deleted assets}}", unknown));
        }

        return names.Count <= 3
            ? string.Join(", ", names)
            : text.T("{0} and {1} more", string.Join(", ", names.Take(3)), names.Count - 3);
    }
}
