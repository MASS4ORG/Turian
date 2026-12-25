using System.Globalization;

namespace Gaya.Ai;

/// <summary>The current conversation: history, open approvals, queued messages and the composer.</summary>
public sealed partial class ChatPanel
{
    void Conversation(Gui gui)
    {
        // A new chat shows the others above the composer, so that one of them can go on.
        if (shown is null)
        {
            Chats(gui);
        }
        else
        {
            Transcript(gui);
            if (reading)
            {
                ChatUi.Note(gui, T(L("Reading the chat from the agent…")));
            }
        }

        Approvals(gui);
        Queue(gui);
        AgentCard(gui);
        ComposerArea(gui);
    }

    // Approvals stay in view until answered; only a click or a focused button answers them, never the composer.
    void Approvals(Gui gui)
    {
        if (model.Current is not { Approvals.Count: > 0 } thread)
        {
            return;
        }

        using (gui.Node(-1, -1, PanelId + "/approvals").ExpandWidth().Direction(Axis.Vertical).MaxHeight(
                   Theme.Scale(360f)).Padding(Theme.Scale(1f)).Gap(Theme.Scale(Theme.Gap)).Enter())
        {
            gui.ScrollY();
            foreach (var approval in thread.Approvals.ToList())
            {
                Approval(gui, thread, approval);
            }
        }
    }

    void Approval(Gui gui, ChatThread thread, ApprovalRequested approval)
    {
        var id = $"{PanelId}/approval/{approval.Id}";
        var call = thread.Entries.OfType<ToolEntry>().LastOrDefault(e => e.Call.Id == approval.ToolCallId)?.Call;
        using (gui.Node(-1, -1, id).ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Gap))
                   .Padding(Theme.Scale(10f)).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRect(gui.CurrentNode.Rect, Theme.Field, Theme.Scale(Theme.Radius + 2f));
                gui.DrawRectBorder(gui.CurrentNode.Rect, Theme.Warning, Theme.Scale(1f),
                    Theme.Scale(Theme.Radius + 2f));
            }

            ApprovalText(gui, approval, call);
            for (var i = 0; i < (call?.Edits.Count ?? 0); i++)
            {
                Edit(gui, call!.Edits[i], $"{id}/edit{i}");
            }

            ApprovalButtons(gui, thread, approval, id);
        }
    }

    void ApprovalText(Gui gui, ApprovalRequested approval, ToolCall? call)
    {
        ChatUi.Selectable(gui, approval.Title, size: ChatUi.BodySize);
        var font = gui.Fonts.ResolveRole(FontRole.Code);
        if (call is not null && call.Title != approval.Title && call.Title != approval.Detail)
        {
            ChatUi.Selectable(gui, call.Title, font: font, size: ChatUi.SmallSize);
        }

        if (approval.Detail.Length > 0)
        {
            ChatUi.Selectable(gui, approval.Detail, Theme.InkDim, font, ChatUi.SmallSize);
        }
    }

    void ApprovalButtons(Gui gui, ChatThread thread, ApprovalRequested approval, string id)
    {
        var options = approval.Options.Select(static o => (o.Id, o.Name)).ToList();
        if (approval.Options.All(static o => o.Answer != ApprovalAnswer.Deny))
        {
            options.Add((string.Empty, T(L("Refuse"))));
        }

        // Stacked, so long option names are never cut off.
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(4f)).Enter())
        {
            foreach (var (option, name) in options)
            {
                var button = gui.Button(name, id: $"{id}/option/{option}");
                gui.Tooltip(button, name, maxWidth: Theme.Scale(360f), id: $"{id}/tip/{option}");
                if (button.Clicked)
                {
                    model.Service.Answer(thread, approval, option.Length == 0 ? null : option);
                    gui.RequestFrame();
                }
            }
        }
    }

    void Queue(Gui gui)
    {
        if (model.Current is not { Queued.Count: > 0 } thread)
        {
            return;
        }

        using (gui.Node(-1, -1, PanelId + "/queue").ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(2f))
                   .Enter())
        {
            for (var i = 0; i < thread.Queued.Count; i++)
            {
                var prompt = thread.Queued[i];
                using (gui.Node(-1, Theme.Scale(22f), $"{PanelId}/queued/{i}").ExpandWidth()
                           .Direction(Axis.Horizontal).Gap(Theme.Scale(6f)).AlignContentY(0.5f).Enter())
                {
                    gui.DrawText(T(L("Queued")), ChatUi.SmallSize, Theme.InkDim, centerInRect: false);
                    using (gui.Node().ExpandWidth().ExpandHeight().AlignContentY(0.5f).Enter())
                    {
                        gui.ClipContent();
                        gui.DrawText(ChatText.FirstLine(prompt.Text, 120), ChatUi.SmallSize, Theme.Ink,
                            centerInRect: false);
                    }

                    if (ChatUi.IconButton(gui, Icons.Close, T(L("Remove from queue")), $"{PanelId}/unqueue/{i}"))
                    {
                        model.Service.Unqueue(thread, i);
                        gui.RequestFrame();
                    }
                }
            }
        }
    }

    // What stands between the user and the agent: not installed, signed out or broken.
    void AgentCard(Gui gui)
    {
        if (model.Agent is not { Status: { } status } agent || status.Availability == AgentAvailability.Ready)
        {
            return;
        }

        var id = PanelId + "/agent";
        var message = Trouble(status.Availability, agent.Provider.Name);
        using (gui.Node(-1, -1, id).ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(4f))
                   .Padding(Theme.Scale(8f)).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRect(gui.CurrentNode.Rect, Theme.Field, Theme.Scale(Theme.Radius + 2f));
            }

            ChatUi.Note(gui, message, Theme.Warning);
            if (status.Message is { Length: > 0 } detail && detail != message)
            {
                ChatUi.Note(gui, detail);
            }

            CardButtons(gui, agent, status, id);
        }
    }

    string Trouble(AgentAvailability availability, string name)
    {
        var message = availability switch
        {
            AgentAvailability.NotInstalled => T(L("{0} is not installed.")),
            AgentAvailability.SignedOut => T(L("{0} is signed out.")),
            _ => T(L("{0} did not answer as expected.")),
        };
        return string.Format(CultureInfo.CurrentCulture, message, name);
    }

    void CardButtons(Gui gui, ProviderState agent, AgentStatus status, string id)
    {
        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(Theme.Scale(6f)).Enter())
        {
            if (status.Availability == AgentAvailability.SignedOut && status.SignIn is not null
                && ChatUi.Button(gui, T(L("Sign in")), id + "/signIn", primary: true))
            {
                model.SignIn(agent, gui.Input.SetClipboardText);
            }

            if (status.Availability == AgentAvailability.NotInstalled && status.InstallUrl is { } url
                && ChatUi.Button(gui, T(L("Install")), id + "/install", primary: true))
            {
                OpenLink(url);
            }

            if (ChatUi.Button(gui, T(L("Refresh")), id + "/refresh", !agent.Refreshing))
            {
                model.Service.Refresh(agent.Provider.Id, model.Folder, force: true);
            }
        }
    }
}
