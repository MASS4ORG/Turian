using System.Globalization;

namespace Gaya.Ai;

/// <summary>
/// Edits <see cref="AiSettings"/>: one card per provider with its state, a switch and, unfolded, its account, program,
/// environment and models; then adding providers, the order of the favorite models and the mode new chats start in.
/// </summary>
/// <param name="services">Where the settings and the chat are.</param>
public sealed partial class ProvidersEditor(IServiceProvider services) : ISettingsFieldEditor
{
    /// <summary>What the user is adding beside the known APIs.</summary>
    enum Adding
    {
        Nothing,
        Server,
        Agent,
    }

    readonly HashSet<string> unfolded = [];

    // Texts being typed, by field; one goes into the settings when its field is left.
    readonly Dictionary<string, string> typed = [];
    IReadOnlyList<ProviderState> providers = [];
    string root = string.Empty;
    Action? pending;
    Adding adding;
    bool addOpen;
    bool modeOpen;

    static ThemeTokens Theme => ThemeTokens.Current;

    AiSettings Settings => services.GetRequiredService<AiSettings>();

    ChatModel Model => services.GetRequiredService<ChatModel>();

    /// <inheritdoc />
    public bool FullWidth => true;

    string T(string source) => Model.T(source);

    string T(string format, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, Model.T(format), values);

    /// <inheritdoc />
    public void Draw(Gui gui, SettingsFieldContext field)
    {
        ArgumentNullException.ThrowIfNull(gui);
        ArgumentNullException.ThrowIfNull(field);
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare(gui, field.Id);
        }

        using (gui.Node(-1, -1, root + "/ai").ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Gap).Enter())
        {
            gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(Theme.RowHeight));
            Header(gui);
            foreach (var agent in providers)
            {
                Card(gui, agent);
            }

            Add(gui);
            Favorites(gui);
            DefaultMode(gui);
        }

        // After the last node, so that both passes draw the same.
        if (gui.Pass == Pass.Pass2Render && pending is { } act)
        {
            pending = null;
            act();
            gui.RequestFrame();
        }
    }

    void Prepare(Gui gui, string id)
    {
        (root, providers) = (id, Model.Service.Providers);
        Model.Refresh(force: false);
        if (providers.Any(static p => p.Refreshing))
        {
            gui.RequestFrameIn(0.25);
        }
    }

    // Applied at the end of the frame and then saved.
    void Edit(Action act) => pending = () =>
    {
        act();
        Model.SaveSettings();
    };

    static LayoutNode Row(Gui gui, string id, float? height = null) => gui.Node(-1, height ?? Theme.HeaderHeight, id)
        .ExpandWidth()
        .Direction(Axis.Horizontal).Gap(Theme.Gap).AlignContentY(0.5f);

    static void Text(Gui gui, string text, Color? color = null) =>
        gui.DrawText(text, ChatUi.BodySize, color ?? Theme.Ink, centerInRect: false);

    // The label column every row of a card shares.
    static void Label(Gui gui, string text)
    {
        using (gui.Node(Theme.FieldWidth, -1).ExpandHeight().AlignContentY(0.5f).Enter())
        {
            gui.ClipContent();
            Text(gui, text, Theme.InkDim);
        }
    }

    void Header(Gui gui)
    {
        using (Row(gui, root + "/providers", Theme.MenuHeight).Enter())
        {
            using (gui.Node().ExpandWidth().ExpandHeight().AlignContentY(0.5f).Enter())
            {
                gui.DrawText(T(L("Providers")), Theme.FontSizeSubtitle, Theme.Ink, centerInRect: false);
            }

            var looked = providers.Select(static p => p.RefreshedAt).DefaultIfEmpty().Max();
            if (looked > DateTimeOffset.MinValue)
            {
                Text(gui, T(L("Checked: {0}"), ChatText.Age(looked, DateTimeOffset.UtcNow, T)), Theme.InkFaint);
            }

            if (ChatUi.IconButton(gui, Icons.Refresh, T(L("Check all providers again")), root + "/refresh",
                    !Model.Off && !providers.Any(static p => p.Refreshing)))
            {
                pending = () => Model.Refresh(force: true);
            }
        }
    }

    void Card(Gui gui, ProviderState agent)
    {
        var provider = agent.Provider;
        var id = $"{root}/agent/{provider.Id}";
        var open = unfolded.Contains(provider.Id);
        using (gui.Node(-1, -1, id).ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Gap)
                   .Padding(Theme.Padding * 2f, Theme.Padding).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRectBorder(gui.CurrentNode.Rect, Theme.Border, Theme.BorderWidth, Theme.Radius + Theme.RadiusSmall);
            }

            using (Row(gui, id + "/head", Theme.RowHeight * 2f).Enter())
            {
                Summary(gui, agent, id, open);
                var enabled = Settings.IsEnabled(provider.Id);
                if (gui.Toggle(ref enabled, id: id + "/enabled").Changed)
                {
                    Edit(() => Settings.SetEnabled(provider.Id, enabled));
                }
            }

            if (open)
            {
                Details(gui, agent, id);
            }
        }
    }

    void Summary(Gui gui, ProviderState agent, string id, bool open)
    {
        using (Row(gui, id + "/open", -1f).ExpandHeight().Enter())
        {
            if (ChatUi.Clicked(gui))
            {
                pending = () => _ = open ? unfolded.Remove(agent.Provider.Id) : unfolded.Add(agent.Provider.Id);
            }

            ChatUi.Icon(gui, open ? Icons.CaretDown : Icons.CaretRight, Theme.InkDim, Theme.FontSizeTiny);
            ChatUi.Logo(gui, agent.Provider, id + "/logo", Theme.RowHeight);
            using (gui.Node().ExpandWidth().ExpandHeight().Direction(Axis.Vertical).Gap(Theme.Spacing / 2f)
                       .AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                var version = agent.Status?.Version;
                Text(gui, version is null ? agent.Provider.Name : $"{agent.Provider.Name}  {version}");
                var (state, color) = StateOf(agent);
                gui.DrawText(state, ChatUi.SmallSize, color, centerInRect: false);
            }
        }
    }

    (string Text, Color Color) StateOf(ProviderState agent)
    {
        if (Model.Off || !Settings.IsEnabled(agent.Provider.Id))
        {
            return (T(L("Off")), Theme.InkFaint);
        }

        return agent.Status switch
        {
            null => (T(L("Checking…")), Theme.InkDim),
            { Availability: AgentAvailability.Ready } when agent.Error is { } error => (error, Theme.Warning),
            { Availability: AgentAvailability.Ready, Plan: { } plan } => (T(L("Signed in · {0}"), plan), Theme.Success),
            { Availability: AgentAvailability.Ready } => (T(L("Ready")), Theme.Success),
            { Availability: AgentAvailability.SignedOut } => (T(L("Signed out")), Theme.Warning),
            { Message: { } message, Availability: AgentAvailability.Failed } => (message, Theme.Error),
            { Message: { } message } => (message, Theme.InkDim),
            _ => (T(L("Not available")), Theme.InkDim),
        };
    }

    void Add(Gui gui)
    {
        if (adding != Adding.Nothing)
        {
            AddForm(gui);
            return;
        }

        using (Row(gui, root + "/addRow", Theme.MenuHeight).Enter())
        {
            if (ChatUi.Button(gui, Content.Row(gui.ResolveIcon(Icons.Add), T(L("Add provider"))), root + "/add"))
            {
                addOpen = true;
            }
        }

        gui.ContextMenu(ref addOpen, menu =>
        {
            foreach (var preset in ApiPreset.All.Where(p => IsFree(p.Endpoint.Name)))
            {
                menu.Item(preset.Endpoint.Name, () => Append(preset.Endpoint));
            }

            menu.Separator()
                .Item(T(L("OpenAI-compatible server…")), () => adding = Adding.Server)
                .Item(T(L("ACP agent…")), () => adding = Adding.Agent);
        }, id: root + "/addMenu");
    }

    bool IsFree(string name) => providers.All(p => !p.Provider.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    void Append(ApiEndpoint endpoint) => Edit(() =>
    {
        Settings.Endpoints.Add(endpoint);
        unfolded.Add(endpoint.Id);
    });

    void AddForm(Gui gui)
    {
        var server = adding == Adding.Server;
        var id = root + "/new";
        var name = New(gui, id + "/name", T(L("Name")), string.Empty);
        var target = server
            ? New(gui, id + "/target", T(L("Address")), "https://example.com/v1")
            : New(gui, id + "/target", T(L("Command")), "my-agent --acp");
        var key = server ? New(gui, id + "/key", T(L("Key variable")), "MY_API_KEY") : string.Empty;
        using (Row(gui, id + "/buttons", Theme.MenuHeight).Enter())
        {
            var ready = name.Length > 0 && target.Length > 0 && IsFree(name);
            if (ChatUi.Button(gui, T(L("Add")), id + "/ok", ready, primary: true))
            {
                CloseForm();
                if (server)
                {
                    Append(new(name, target, key));
                }
                else
                {
                    Edit(() => AppendAgent(new(name, target)));
                }
            }

            if (ChatUi.Button(gui, T(L("Cancel")), id + "/cancel"))
            {
                pending = CloseForm;
            }
        }
    }

    void AppendAgent(CustomAgent agent)
    {
        Settings.CustomAgents.Add(agent);
        unfolded.Add(agent.Id);
        Model.RebuildProviders();
    }

    void CloseForm()
    {
        adding = Adding.Nothing;
        foreach (var field in typed.Keys.Where(k => k.StartsWith(root + "/new/", StringComparison.Ordinal)).ToList())
        {
            typed.Remove(field);
        }
    }

    // A labeled field for something that does not exist yet; its text stays here until a button takes it.
    string New(Gui gui, string id, string label, string hint)
    {
        using (Row(gui, id + "/row").Enter())
        {
            Label(gui, label);
            return Draft(gui, id, hint);
        }
    }

    string Draft(Gui gui, string id, string hint)
    {
        var text = typed.GetValueOrDefault(id, string.Empty);
        ChatUi.Low(gui.TextInput(ref text, hint, id: id).ExpandWidth());
        typed[id] = text;
        return text.Trim();
    }

    void DefaultMode(Gui gui)
    {
        // Agents share names such as Ask and Plan, whatever they call the mode themselves.
        var modes = providers.SelectMany(static p => p.Catalog?.Modes ?? []).Select(static m => m.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var own = T(L("the agent's own"));
        var current = Settings.DefaultMode.Length > 0 ? Settings.DefaultMode : own;
        using (Row(gui, root + "/modeRow", Theme.MenuHeight).Enter())
        {
            Label(gui, T(L("New chats start in")));
            if (ChatUi.Button(gui, current, root + "/mode"))
            {
                modeOpen = true;
            }
        }

        gui.ContextMenu(ref modeOpen, menu =>
        {
            menu.Item(own, () => Edit(() => Settings.DefaultMode = string.Empty));
            foreach (var mode in modes)
            {
                menu.Item(mode, () => Edit(() => Settings.DefaultMode = mode));
            }
        }, id: root + "/modeMenu");
    }
}
