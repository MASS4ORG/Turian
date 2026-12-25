using System.Globalization;

namespace Gaya.Ai;

/// <summary>
/// The button under the composer and the dialog it opens: every favorite model first, then the models of each agent,
/// and beside them the reasoning levels of the chosen model.
/// </summary>
sealed class ModelPicker(ChatModel model, Action<string> openLink)
{
    const string Id = ChatPanel.PanelId + "/picker";
    const string ListId = Id + "/list";

    /// <summary>A model to choose; null is the agent's own.</summary>
    sealed record Choice(ProviderState Agent, AgentModel? Model);

    /// <summary>A heading and the models the search leaves below it; without an agent they are the favorites.</summary>
    sealed record Group(ProviderState? Agent, IReadOnlyList<Choice> Choices);

    bool open;
    string search = string.Empty;
    int highlight;
    bool reveal;
    Rect view;

    // What the first pass saw; a click changes it for the next frame.
    IReadOnlyList<Group> groups = [];
    AgentModel? chosen;

    static ThemeTokens Theme => ThemeTokens.Current;

    string T(string source) => model.T(source);

    /// <summary>The button; its label is cut to <c>width</c> when one is given.</summary>
    public void Button(Gui gui, float? width)
    {
        var agent = model.Agent;
        var name = model.Model?.Name ?? agent?.Provider.Name ?? T(L("No agent"));
        var label = model.Effort is { } effort ? $"{name} · {ChatText.Effort(effort, T)}" : name;
        if (ChatUi.FittedButton(gui, label, Id, width, agent?.Provider.Icon ?? Icons.Chat,
                agent?.Provider.Name ?? T(L("Turn on a provider in Settings > AI."))))
        {
            (open, search, highlight) = (true, string.Empty, 0);
            gui.ScrollToTop(ListId);
            model.Refresh(force: false);
            gui.RequestFrame();
        }
    }

    public void Popup(Gui gui)
    {
        // Drawn while closed too, so it knows it closed. It writes its own state back over the flag, which would
        // undo a choice made inside it; hence the copy.
        var shown = open;
        gui.ModalPopup(ref shown, () => Body(gui), T(L("Model")), id: Id + "/popup").Width(Theme.Scale(560f));
        if (open && !shown)
        {
            Done(gui);
        }

        open &= shown;
    }

    void Done(Gui gui)
    {
        open = false;
        model.FocusComposer = true;
        gui.RequestFrame();
    }

    void Body(Gui gui)
    {
        var before = search;
        var field = gui.TextInput(ref search, T(L("Search models")), grabFocus: true, id: Id + "/search");
        field.ExpandWidth();
        if (search != before)
        {
            highlight = 0;
            gui.ScrollToTop(ListId);
        }

        if (gui.Pass == Pass.Pass1Build)
        {
            (groups, chosen) = (Groups(), model.Model);
        }
        else
        {
            Keys(gui, field, [.. groups.SelectMany(static g => g.Choices)]);
        }

        using (gui.Node(-1, Theme.Scale(380f)).ExpandWidth().Direction(Axis.Horizontal).Gap(Theme.Scale(8f)).Enter())
        {
            using (gui.Node(-1, -1, ListId).Expand().Enter())
            {
                gui.ScrollY();
                view = gui.CurrentNode.Rect;
                using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(1f)).Enter())
                {
                    var index = 0;
                    foreach (var group in groups)
                    {
                        Draw(gui, group, ref index);
                    }
                }
            }

            Reasoning(gui);
        }
    }

    // Belongs to the model in use, which a click on another one changes at once.
    void Reasoning(Gui gui)
    {
        using (gui.Node(Theme.Scale(150f), -1, Id + "/reasoning").ExpandHeight().Direction(Axis.Vertical)
                   .Gap(Theme.Scale(3f)).Enter())
        {
            gui.ScrollY();
            using (gui.Node(-1, Theme.Scale(24f)).ExpandWidth().AlignContentY(0.5f).Enter())
            {
                gui.DrawText(T(L("Reasoning")), ChatUi.BodySize, Theme.InkDim, centerInRect: false);
            }

            if (chosen is not { Efforts.Count: > 0 })
            {
                ChatUi.Note(gui, T(L("This model has no levels to choose.")), Theme.InkFaint);
                return;
            }

            foreach (var effort in chosen.Efforts)
            {
                var name = ChatText.Effort(effort, T);
                if (gui.Button(effort == chosen.DefaultEffort ? $"{name} ({T(L("default"))})" : name,
                        classes: effort == model.Effort ? ["primary"] : null, id: $"{Id}/effort/{effort}")
                    .ExpandWidth().Clicked)
                {
                    model.SetEffort(effort);
                    Done(gui);
                }
            }
        }
    }

    void Keys(Gui gui, ControlNode field, List<Choice> choices)
    {
        highlight = Math.Clamp(highlight, 0, Math.Max(0, choices.Count - 1));
        if (!gui.HasFocus(field.Id) || choices.Count == 0)
        {
            return;
        }

        var step = gui.Input.IsKeyPressed(KeyboardKey.Down) ? 1 : gui.Input.IsKeyPressed(KeyboardKey.Up) ? -1 : 0;
        if (step != 0)
        {
            highlight = Math.Clamp(highlight + step, 0, choices.Count - 1);
            reveal = highlight > 0;
            if (!reveal)
            {
                gui.ScrollToTop(ListId);
            }

            gui.RequestFrame();
        }
        else if (field.Submitted)
        {
            Choose(gui, choices[highlight]);
            Done(gui);
        }
    }

    void Choose(Gui gui, Choice choice)
    {
        model.SelectModel(choice.Agent.Provider.Id, choice.Model);

        // The dialog keeps the keyboard until it closes.
        model.FocusComposer = false;
        gui.RequestFrame();
    }

    bool Matches(params string?[] texts) =>
        search.Length == 0 || texts.Any(t => t?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);

    bool Matches(Choice choice) =>
        Matches(choice.Agent.Provider.Name, choice.Model?.Name, choice.Model?.Id);

    List<Group> Groups()
    {
        var agents = model.Agents;
        var offered = agents.ToDictionary(static a => a, Offered);
        var favorites = offered.Values.SelectMany(static c => c).Where(IsFavorite)
            .OrderBy(c => model.Settings.FavoriteModels.IndexOf(KeyOf(c))).Where(Matches).ToList();
        var found = new List<Group>();
        if (favorites.Count > 0)
        {
            found.Add(new(null, favorites));
        }

        foreach (var agent in agents)
        {
            var rest = offered[agent].Where(c => !IsFavorite(c) && Matches(c)).ToList();
            if (rest.Count > 0 || (offered[agent].Count == 0 && Matches(agent.Provider.Name)))
            {
                found.Add(new(agent, rest));
            }
        }

        return found;
    }

    static string KeyOf(Choice choice) => AiSettings.Key(choice.Agent.Provider.Id, choice.Model?.Id ?? string.Empty);

    bool IsFavorite(Choice choice) => model.Settings.FavoriteModels.Contains(KeyOf(choice));

    // What an agent that can be used has to choose from; its own model where it lists none.
    List<Choice> Offered(ProviderState agent)
    {
        if (agent.Status is { Availability: not AgentAvailability.Ready })
        {
            return [];
        }

        var choices = model.Offered(agent).Select(m => new Choice(agent, m)).ToList();
        if (choices.Count == 0 && agent.Catalog is { Models.Count: 0 })
        {
            choices.Add(new(agent, null));
        }

        return choices;
    }

    void Draw(Gui gui, Group group, ref int index)
    {
        if (group.Agent is { } agent)
        {
            AgentHeader(gui, agent);
        }
        else
        {
            using (Row(gui, Id + "/favorites").Enter())
            {
                gui.DrawText(T(L("Favorites")), ChatUi.BodySize, Theme.InkDim, centerInRect: false);
            }
        }

        foreach (var choice in group.Choices)
        {
            Entry(gui, choice, group.Agent is null, index++ == highlight);
        }
    }

    void AgentHeader(Gui gui, ProviderState agent)
    {
        var provider = agent.Provider;
        using (Row(gui, $"{Id}/agent/{provider.Id}").Enter())
        {
            if (Star(gui, model.Settings.IsFavoriteProvider(provider.Id), $"{Id}/star/{provider.Id}"))
            {
                model.ToggleFavoriteProvider(provider.Id);
                gui.RequestFrame();
            }

            ChatUi.Logo(gui, provider, $"{Id}/logo/{provider.Id}");
            using (gui.Node().ExpandWidth().ExpandHeight().AlignContentY(0.5f).Enter())
            {
                gui.DrawText(provider.Name, ChatUi.BodySize, Theme.InkDim, centerInRect: false);
            }

            Action(gui, agent);
        }
    }

    // What an agent that cannot be used offers instead of models.
    void Action(Gui gui, ProviderState agent)
    {
        var id = $"{Id}/action/{agent.Provider.Id}";
        var status = agent.Status;
        if (agent.Refreshing && status is null)
        {
            ChatUi.Note(gui, T(L("checking…")));
            return;
        }

        switch (status?.Availability)
        {
            case AgentAvailability.NotInstalled when status.InstallUrl is { } url:
                if (ChatUi.Button(gui, agent.Provider.Kind == AgentKind.Api ? T(L("Get a key")) : T(L("Install")), id))
                {
                    openLink(url);
                }

                break;
            case AgentAvailability.SignedOut when status.SignIn is not null:
                if (ChatUi.Button(gui, T(L("Sign in")), id))
                {
                    model.SignIn(agent, gui.Input.SetClipboardText);
                }

                break;
            case AgentAvailability.Ready or null:
                break;
            default:
                Retry(gui, agent, id);
                break;
        }
    }

    void Retry(Gui gui, ProviderState agent, string id)
    {
        if (ChatUi.Button(gui, T(L("Refresh")), id, !agent.Refreshing))
        {
            model.Service.Refresh(agent.Provider.Id, model.Folder, force: true);
        }
    }

    void Entry(Gui gui, Choice choice, bool withLogo, bool highlighted)
    {
        var (provider, entry) = (choice.Agent.Provider, choice.Model);
        var key = entry?.Id ?? "default";
        var current = model.ProviderId == provider.Id && model.Model?.Id == entry?.Id;
        using (Row(gui, $"{Id}/model/{provider.Id}/{key}").Enter())
        {
            Backdrop(gui, current, highlighted);
            if (entry is not null
                && Star(gui, model.Settings.IsFavoriteModel(provider.Id, entry.Id), $"{Id}/star/{provider.Id}/{key}"))
            {
                model.ToggleFavoriteModel(provider.Id, entry.Id);
                gui.RequestFrame();
            }

            if (withLogo)
            {
                ChatUi.Logo(gui, provider, $"{Id}/logo/{provider.Id}/{key}");
            }

            Name(gui, choice, key);
            if (current)
            {
                ChatUi.Icon(gui, Icons.Check, Theme.Ink);
            }
        }
    }

    void Name(Gui gui, Choice choice, string key)
    {
        var (provider, entry) = (choice.Agent.Provider, choice.Model);
        using (gui.Node(-1, -1, $"{Id}/pick/{provider.Id}/{key}").ExpandWidth().ExpandHeight().AlignContentY(0.5f)
                   .Enter())
        {
            gui.ClipContent();
            gui.DrawText(entry?.Name ?? string.Format(CultureInfo.CurrentCulture, T(L("{0} (its own model)")),
                provider.Name), ChatUi.BodySize, Theme.Ink, centerInRect: false);
            if (ChatUi.Clicked(gui))
            {
                Choose(gui, choice);

                // With levels to choose the dialog stays, since the next click is one of them.
                if (entry is not { Efforts.Count: > 0 })
                {
                    Done(gui);
                }
            }

            if (entry?.Description is { Length: > 0 } description)
            {
                gui.Tooltip(gui.CurrentNode, description, maxWidth: Theme.Scale(360f),
                    id: $"{Id}/tip/{provider.Id}/{key}");
            }
        }
    }

    // Marks the model in use and the one Enter takes, and scrolls the latter into view after a key moved it.
    void Backdrop(Gui gui, bool current, bool highlighted)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        var row = gui.CurrentNode.Rect;
        if (current)
        {
            gui.DrawBackgroundRect(Theme.AccentFill, Theme.Scale(Theme.RadiusSmall));
        }

        if (!highlighted)
        {
            return;
        }

        gui.DrawRectBorder(row, Theme.Accent, Theme.Scale(1f), Theme.Scale(Theme.RadiusSmall));
        if (reveal && row.H > 0)
        {
            reveal = false;
            var above = Math.Min(0f, row.Y - view.Y);
            var below = Math.Max(0f, row.Y + row.H - (view.Y + view.H));
            gui.ScrollBy(ListId, new(0f, above + below));
        }
    }

    static LayoutNode Row(Gui gui, string id) => gui.Node(-1, Theme.Scale(24f), id).ExpandWidth()
        .Direction(Axis.Horizontal).Gap(Theme.Scale(6f)).Padding(Theme.Scale(4f), 0).AlignContentY(0.5f);

    bool Star(Gui gui, bool favorite, string id) => ChatUi.IconButton(gui,
        favorite ? Icons.Favorited : Icons.Favorite, favorite ? T(L("Unfavorite")) : T(L("Favorite")), id,
        color: favorite ? Theme.Warning : Theme.InkFaint);
}
