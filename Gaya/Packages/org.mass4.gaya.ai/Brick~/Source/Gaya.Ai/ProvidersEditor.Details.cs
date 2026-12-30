namespace Gaya.Ai;

/// <summary>What an unfolded provider shows: account, program or address, environment and removal.</summary>
public sealed partial class ProvidersEditor
{
    void Details(Gui gui, ProviderState agent, string id)
    {
        var provider = agent.Provider;
        Account(gui, agent, id);
        if (Settings.Endpoints.Find(e => e.Id == provider.Id) is { } endpoint)
        {
            Endpoint(gui, endpoint, id);
        }
        else if (provider.Kind == AgentKind.CommandLine)
        {
            Program(gui, provider.Id, id);
            Environment(gui, provider.Id, id);
        }

        Models(gui, agent, id);
        if (provider.Kind == AgentKind.Api)
        {
            Prices(gui, provider.Id, id);
        }

        if (IsOwn(provider.Id) && ChatUi.Button(gui, T(L("Remove provider")), id + "/remove"))
        {
            pending = () =>
            {
                Settings.Remove(provider.Id);
                Model.SaveSettings();
                Model.RebuildProviders();
            };
        }
    }

    bool IsOwn(string providerId) => Settings.Endpoints.Exists(e => e.Id == providerId)
        || Settings.CustomAgents.Exists(a => a.Id == providerId);

    void Account(Gui gui, ProviderState agent, string id)
    {
        var status = agent.Status;
        using (Row(gui, id + "/account", Theme.MenuHeight).Enter())
        {
            Label(gui, agent.Provider.Kind == AgentKind.Api ? T(L("Key")) : T(L("Account")));
            var signedOut = status?.Availability == AgentAvailability.SignedOut;
            if (status?.SignIn is not null && ChatUi.Button(gui, signedOut ? T(L("Sign in")) : T(L("Switch account")),
                    id + "/signIn", primary: signedOut))
            {
                pending = () => Model.SignIn(agent, gui.Input.SetClipboardText);
            }

            if (status is { SignOut: not null, Availability: AgentAvailability.Ready }
                && ChatUi.Button(gui, T(L("Sign out")), id + "/signOut"))
            {
                pending = () => Model.SignOut(agent, gui.Input.SetClipboardText);
            }

            if (status?.InstallUrl is { } url && ChatUi.Button(gui, agent.Provider.Kind == AgentKind.Api
                    ? T(L("Get a key")) : status.Availability == AgentAvailability.NotInstalled
                        ? T(L("Install")) : T(L("Help")), id + "/install"))
            {
                pending = () => ShellOpen.TryOpen(url);
            }

            if (ChatUi.Button(gui, T(L("Check again")), id + "/refresh",
                    !Model.Off && !agent.Refreshing && Settings.IsEnabled(agent.Provider.Id)))
            {
                pending = () => Model.Service.Refresh(agent.Provider.Id, Model.Folder, force: true);
            }
        }
    }

    void Endpoint(Gui gui, ApiEndpoint endpoint, string id)
    {
        Field(gui, id + "/address", T(L("Address")), endpoint.BaseAddress, "https://example.com/v1",
            text => Replace(endpoint, endpoint with { BaseAddress = text }));
        Field(gui, id + "/key", T(L("Key variable")), endpoint.KeyVariable, T(L("No key")),
            text => Replace(endpoint, endpoint with { KeyVariable = text }));
        ChatUi.Note(gui, T(L("The name of the environment variable with the key. The key itself is never stored.")));
    }

    void Replace(ApiEndpoint old, ApiEndpoint changed)
    {
        Settings.Endpoints[Settings.Endpoints.IndexOf(old)] = changed;
        Model.Reconfigure(changed.Id);
    }

    void Program(Gui gui, string providerId, string id)
    {
        var options = Settings.OptionsFor(providerId);
        if (Settings.CustomAgents.Find(a => a.Id == providerId) is { } own)
        {
            Field(gui, id + "/command", T(L("Command")), own.Command, "my-agent --acp", text =>
            {
                Settings.CustomAgents[Settings.CustomAgents.IndexOf(own)] = own with { Command = text };
                Model.Reconfigure(providerId);
            });
        }
        else
        {
            Option(gui, id + "/path", T(L("Program path")), providerId, options.Program,
                T(L("Found by itself")), static (o, text) => o with { Program = text });
            Option(gui, id + "/arguments", T(L("Launch arguments")), providerId, options.Arguments, string.Empty,
                static (o, text) => o with { Arguments = text });
        }

        if (AgentProviders.HomeVariable(providerId) is { } home)
        {
            Option(gui, id + "/home", T(L("Configuration folder")), providerId, options.Home,
                $"{home}, {T(L("the usual one"))}", static (o, text) => o with { Home = text });
        }
    }

    void Option(Gui gui, string id, string label, string providerId, string saved, string hint,
        Func<AgentOptions, string, AgentOptions> change) =>
        Field(gui, id, label, saved, hint, text => Set(providerId, o => change(o, text)));

    void Set(string providerId, Func<AgentOptions, AgentOptions> change)
    {
        Settings.Change(providerId, change);
        Model.Reconfigure(providerId);
    }

    void Environment(Gui gui, string providerId, string id)
    {
        var variables = Settings.OptionsFor(providerId).Environment;
        ChatUi.Note(gui, T(L("Environment variables. They are stored as plain text in your settings.")));
        foreach (var (name, value) in variables)
        {
            using (Row(gui, $"{id}/variable/{name}").Enter())
            {
                Label(gui, name);
                Input(gui, $"{id}/variable/{name}/value", value, string.Empty,
                    text => Set(providerId, o => o with { Environment = With(o, name, text) }));
                if (ChatUi.IconButton(gui, Icons.Delete, T(L("Remove variable")), $"{id}/variable/{name}/remove"))
                {
                    pending = () => Set(providerId, o => o with { Environment = With(o, name, null) });
                }
            }
        }

        using (Row(gui, id + "/newVariable").Enter())
        {
            string added;
            using (gui.Node(Theme.FieldWidth, -1).Enter())
            {
                added = Draft(gui, id + "/newVariable/name", T(L("Name")));
            }

            var value = Draft(gui, id + "/newVariable/value", T(L("Value")));
            var valid = added.Length > 0 && !added.Contains('=') && !variables.ContainsKey(added);
            if (ChatUi.Button(gui, T(L("Add variable")), id + "/newVariable/add", valid))
            {
                pending = () =>
                {
                    typed.Remove(id + "/newVariable/name");
                    typed.Remove(id + "/newVariable/value");
                    Set(providerId, o => o with { Environment = With(o, added, value) });
                };
            }
        }
    }

    static Dictionary<string, string> With(AgentOptions options, string name, string? value)
    {
        var variables = new Dictionary<string, string>(options.Environment);
        if (value is null)
        {
            variables.Remove(name);
        }
        else
        {
            variables[name] = value;
        }

        return variables;
    }

    void Field(Gui gui, string id, string label, string saved, string hint, Action<string> commit)
    {
        using (Row(gui, id + "/row").Enter())
        {
            Label(gui, label);
            Input(gui, id, saved, hint, commit);
        }
    }

    // Takes the text when the field is left or Enter is pressed, since every change starts the agent again.
    void Input(Gui gui, string id, string saved, string hint, Action<string> commit)
    {
        var text = typed.GetValueOrDefault(id, saved);
        var submitted = ChatUi.Low(gui.TextInput(ref text, hint, id: id).ExpandWidth()).Submitted;
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        if (gui.HasFocus(id) && !submitted)
        {
            typed[id] = text;
        }
        else if (typed.Remove(id) && text.Trim() != saved)
        {
            pending = () => commit(text.Trim());
        }
    }
}
