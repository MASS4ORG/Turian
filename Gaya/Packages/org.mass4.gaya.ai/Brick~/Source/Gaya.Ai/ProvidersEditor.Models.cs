using System.Globalization;

namespace Gaya.Ai;

/// <summary>The models of a provider, their prices, and the order of all favorites.</summary>
public sealed partial class ProvidersEditor
{
    const float ListHeight = 240f;

    void Models(Gui gui, ProviderState agent, string id)
    {
        var provider = agent.Provider.Id;
        var options = Settings.OptionsFor(provider);
        var models = Model.ModelsOf(agent);
        var hidden = models.Count(m => options.HiddenModels.Contains(m.Id));
        Text(gui, hidden == 0 ? T(L("Models: {0}"), models.Count)
            : T(L("Models: {0}, {1} hidden"), models.Count, hidden));
        var search = string.Empty;
        if (models.Count > 8)
        {
            using (Row(gui, id + "/modelFilter/row").Enter())
            {
                search = Draft(gui, id + "/modelFilter", T(L("Filter models")));
            }
        }

        if (models.Count == 0)
        {
            ChatUi.Note(gui, T(L("The models show once the provider is ready.")));
        }
        else
        {
            var rowHeight = Theme.Scale(26f);
            using (gui.Node(-1, Math.Min(models.Count * rowHeight, Theme.Scale(ListHeight)), id + "/models")
                       .ExpandWidth().Enter())
            {
                gui.ScrollY();
                using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Enter())
                {
                    foreach (var model in models.Where(m => m.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                                 || m.Id.Contains(search, StringComparison.OrdinalIgnoreCase)))
                    {
                        ModelRow(gui, provider, options, model, $"{id}/model/{model.Id}");
                    }
                }
            }
        }

        AddModel(gui, provider, options, id + "/newModel");
    }

    void ModelRow(Gui gui, string provider, AgentOptions options, AgentModel model, string id)
    {
        using (Row(gui, id, 26f).Padding(Theme.Scale(4f), 0).Enter())
        {
            var favorite = Settings.IsFavoriteModel(provider, model.Id);
            if (ChatUi.IconButton(gui, favorite ? Icons.Favorited : Icons.Favorite,
                    favorite ? T(L("Unfavorite")) : T(L("Favorite")), id + "/star",
                    color: favorite ? Theme.Warning : Theme.InkFaint))
            {
                Edit(() => Settings.ToggleFavoriteModel(provider, model.Id));
            }

            var shown = !options.HiddenModels.Contains(model.Id);
            using (gui.Node().ExpandWidth().ExpandHeight().Direction(Axis.Horizontal).Gap(Theme.Scale(8f))
                       .AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                Text(gui, model.Name, shown ? Theme.Ink : Theme.InkFaint);
                if (model.Id != model.Name)
                {
                    gui.DrawText(model.Id, ChatUi.SmallSize, Theme.InkFaint, centerInRect: false);
                }
            }

            if (options.CustomModels.Contains(model.Id)
                && ChatUi.IconButton(gui, Icons.Delete, T(L("Remove model")), id + "/remove"))
            {
                pending = () => Set(provider, o => o with
                {
                    CustomModels = [.. o.CustomModels.Where(m => m != model.Id)],
                });
            }

            if (gui.Toggle(ref shown, id: id + "/shown").Changed)
            {
                Edit(() => Settings.Change(provider, o => o with
                {
                    HiddenModels = shown
                        ? [.. o.HiddenModels.Where(m => m != model.Id)]
                        : [.. o.HiddenModels, model.Id],
                }));
            }
        }
    }

    void AddModel(Gui gui, string provider, AgentOptions options, string id)
    {
        using (Row(gui, id + "/row").Enter())
        {
            var name = Draft(gui, id, T(L("Model id the provider does not list")));
            var isNew = name.Length > 0 && !options.CustomModels.Contains(name);
            if (ChatUi.Button(gui, T(L("Add model")), id + "/add", isNew))
            {
                pending = () =>
                {
                    typed.Remove(id);
                    Set(provider, o => o with { CustomModels = [.. o.CustomModels, name] });
                };
            }
        }
    }

    void Prices(Gui gui, string provider, string id)
    {
        var prices = Settings.OptionsFor(provider).Prices;
        ChatUi.Note(gui, T(L("Prices in US dollars per million tokens, for the cost of APIs that do not report it: "
            + "input, cached input, output.")));
        for (var i = 0; i < prices.Count; i++)
        {
            var price = prices[i];
            var row = $"{id}/price/{i}";
            using (Row(gui, row).Enter())
            {
                Label(gui, price.Model);
                Amount(gui, row + "/input", price.Input, T(L("Input")), v => price with { Input = v ?? 0 });
                Amount(gui, row + "/cached", price.CachedInput, T(L("As input")), v => price with { CachedInput = v });
                Amount(gui, row + "/output", price.Output, T(L("Output")), v => price with { Output = v ?? 0 });
                if (ChatUi.IconButton(gui, Icons.Delete, T(L("Remove price")), row + "/remove"))
                {
                    pending = () => Set(provider, o => o with { Prices = [.. o.Prices.Where(p => p != price)] });
                }
            }

            void Amount(Gui ui, string field, decimal? saved, string hint, Func<decimal?, ModelPrice> change) =>
                Input(ui, field, saved?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, hint, text =>
                {
                    if (Parse(text, out var amount))
                    {
                        Set(provider, o => o with
                        {
                            Prices = [.. o.Prices.Select(p => p == price ? change(amount) : p)],
                        });
                    }
                });
        }

        using (Row(gui, id + "/newPrice/row").Enter())
        {
            var model = Draft(gui, id + "/newPrice", T(L("Model id")));
            if (ChatUi.Button(gui, T(L("Add price")), id + "/newPrice/add",
                    model.Length > 0 && prices.All(p => p.Model != model)))
            {
                pending = () =>
                {
                    typed.Remove(id + "/newPrice");
                    Set(provider, o => o with { Prices = [.. o.Prices, new() { Model = model }] });
                };
            }
        }
    }

    // Empty is no price; anything that is not a positive number is not taken.
    static bool Parse(string text, out decimal? amount)
    {
        amount = null;
        if (text.Length == 0)
        {
            return true;
        }

        var valid = decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value);
        amount = value;
        return valid;
    }

    // In the order the model dialog lists them, across all providers.
    void Favorites(Gui gui)
    {
        var favorites = Settings.FavoriteModels;
        if (favorites.Count == 0)
        {
            return;
        }

        using (Row(gui, root + "/favorites", 30f).Enter())
        {
            gui.DrawText(T(L("Favorite models")), Theme.Text(15f), Theme.Ink, centerInRect: false);
        }

        for (var i = 0; i < favorites.Count; i++)
        {
            FavoriteRow(gui, favorites[i], i, favorites.Count);
        }
    }

    void FavoriteRow(Gui gui, string key, int index, int count)
    {
        var id = $"{root}/favorite/{index}";
        var agent = providers.FirstOrDefault(p => key.StartsWith(p.Provider.Id + "/", StringComparison.Ordinal));
        var model = agent is null ? null
            : Model.ModelsOf(agent).FirstOrDefault(m => AiSettings.Key(agent.Provider.Id, m.Id) == key);
        using (Row(gui, id, 26f).Enter())
        {
            ChatUi.Logo(gui, agent?.Provider, id + "/logo");
            using (gui.Node().ExpandWidth().ExpandHeight().AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                Text(gui, model?.Name ?? key[(key.IndexOf('/', StringComparison.Ordinal) + 1)..]);
            }

            if (ChatUi.IconButton(gui, Icons.MoveUp, T(L("Move up")), id + "/up", index > 0))
            {
                Edit(() => Settings.MoveFavorite(index, -1));
            }

            if (ChatUi.IconButton(gui, Icons.MoveDown, T(L("Move down")), id + "/down", index < count - 1))
            {
                Edit(() => Settings.MoveFavorite(index, 1));
            }

            if (ChatUi.IconButton(gui, Icons.Favorited, T(L("Unfavorite")), id + "/remove", color: Theme.Warning))
            {
                Edit(() => Settings.FavoriteModels.Remove(key));
            }
        }
    }
}
