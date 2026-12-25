namespace Gaya.Ai;

/// <summary>
/// The Agent panel: a toolbar, and below it the current conversation, the list of conversations or the usage page.
/// </summary>
public sealed partial class ChatPanel : IPanel
{
    /// <summary>The panel's id in the dock layout.</summary>
    public const string PanelId = "gaya.ai";

    readonly ChatModel model;
    readonly ISourceOpener? opener;
    readonly ILogger logger;
    readonly Func<string, bool> openExternal;
    readonly UsagePage usage;
    readonly ModelPicker picker;
    Gui? wired;
    ChatView view;
    ChatThread? shown;
    ChatThread? deleting;
    ChatThread? renaming;
    string newTitle = string.Empty;
    bool optionsOpen;
    bool shownOnce;
    bool reading;
    Task<bool>? opening;

    /// <summary>Creates the panel.</summary>
    /// <param name="model">The chat.</param>
    /// <param name="opener">Opens a file; null leaves file links without effect.</param>
    /// <param name="logger">Where a failed open is reported.</param>
    /// <param name="openExternal">Opens a folder or web address; the system's opener when null.</param>
    public ChatPanel(ChatModel model, ISourceOpener? opener, ILogger logger, Func<string, bool>? openExternal = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(logger);
        (this.model, this.opener, this.logger) = (model, opener, logger);
        this.openExternal = openExternal ?? ShellOpen.TryOpen;
        usage = new UsagePage(model);
        picker = new ModelPicker(model, url => OpenLink(url));
    }

    static ThemeTokens Theme => ThemeTokens.Current;

    string T(string source) => model.T(source);

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare(gui);
        }

        if (model.Off)
        {
            TurnedOff(gui);
            return;
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Gap))
                   .Padding(Theme.Scale(Theme.Padding)).Enter())
        {
            Toolbar(gui);
            switch (view)
            {
                case ChatView.Chats:
                    Chats(gui);
                    break;
                case ChatView.Usage:
                    usage.Render(gui);
                    break;
                default:
                    Conversation(gui);
                    break;
            }
        }

        Dialogs(gui);
    }

    void TurnedOff(Gui gui)
    {
        using (gui.Node(-1, -1, PanelId + "/off").Expand().Padding(Theme.Scale(16f)).Enter())
        {
            ChatUi.Note(gui, T(L("AI is turned off. Settings > AI > Disable AI turns it on again.")));
        }
    }

    // Both passes draw what this saw.
    void Prepare(Gui gui)
    {
        Wire(gui);
        model.Rendered();
        model.Service.Update();
        view = model.View;
        if (!model.Off)
        {
            LookAtAgents();
        }

        if (!ReferenceEquals(shown, model.Current))
        {
            shown = model.Current;
            ResetTranscript();
            renaming = null;
        }

        (narrow, reading) = (narrowNext, shown is { Reading: true });
        PrepareTranscript(gui);
        CompleteOpen();
        if (model.Current is { State: ChatState.Working } || model.Agents.Any(static a => a.Refreshing))
        {
            gui.RequestFrameIn(0.25);
        }
    }

    // What happens in the background asks the shown window for a frame.
    void Wire(Gui gui)
    {
        if (!ReferenceEquals(wired, gui))
        {
            wired = gui;
            model.Service.Changed += gui.RequestFrame;
        }
    }

    void LookAtAgents()
    {
        if (model.RefreshRequested || !shownOnce)
        {
            model.RefreshOnReturn();
            (model.RefreshRequested, shownOnce) = (false, true);
        }
        else if (model.ProviderId is { } id)
        {
            model.Service.Refresh(id, model.Folder);
        }
    }

    void Toolbar(Gui gui)
    {
        using (gui.Node(-1, Theme.Scale(Theme.RowHeight + 4f), PanelId + "/toolbar").ExpandWidth()
                   .Direction(Axis.Horizontal).Gap(Theme.Scale(Theme.Spacing)).AlignContentY(0.5f).Enter())
        {
            ChatsButton(gui);

            using (gui.Node(-1, -1, PanelId + "/title").ExpandWidth().ExpandHeight().AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                Title(gui);
            }

            if (ChatUi.IconButton(gui, Icons.Add, T(L("New chat")), PanelId + "/new"))
            {
                model.NewChat();
                gui.RequestFrame();
            }

            if (ChatUi.IconButton(gui, Icons.Usage, T(L("Usage")), PanelId + "/usage"))
            {
                Go(gui, view == ChatView.Usage ? ChatView.Conversation : ChatView.Usage);
            }

            if (ChatUi.IconButton(gui, Icons.Options, T(L("Options")), PanelId + "/options"))
            {
                optionsOpen = true;
            }
        }

        gui.ContextMenu(ref optionsOpen, menu => OptionsMenu(menu), id: PanelId + "/optionsMenu");
    }

    void ChatsButton(Gui gui)
    {
        var listing = view == ChatView.Chats;
        var label = $"{T(L("Chats"))} {model.Service.Active.Count}";
        if (ChatUi.Button(gui, Content.Row(gui.ResolveIcon(listing ? Icons.CaretDown : Icons.Chat), label),
                PanelId + "/chats", primary: listing))
        {
            Go(gui, listing ? ChatView.Conversation : ChatView.Chats);
        }
    }

    void Go(Gui gui, ChatView next)
    {
        model.View = next;
        model.FocusComposer = next == ChatView.Conversation;
        if (next == ChatView.Usage)
        {
            usage.Refresh();
        }

        gui.RequestFrame();
    }

    void Title(Gui gui)
    {
        if (view == ChatView.Usage)
        {
            gui.DrawText(T(L("Usage")), ChatUi.BodySize, Theme.Ink, centerInRect: false);
            return;
        }

        if (view == ChatView.Chats)
        {
            gui.DrawText(T(L("All chats")), ChatUi.BodySize, Theme.Ink, centerInRect: false);
            return;
        }

        if (renaming is not null && renaming == model.Current)
        {
            RenameField(gui);
            return;
        }

        var title = model.TitleOf(model.Current);
        gui.DrawText(model.Current is { } current && !model.IsHere(current) && current.WorkingDirectory.Length > 0
            ? $"{title}  ·  {ChatUi.NameOf(current.WorkingDirectory)}" : title, ChatUi.BodySize, Theme.Ink,
            centerInRect: false);
        if (model.Current is { } thread && ChatUi.Clicked(gui, tint: false))
        {
            StartRename(thread);
            gui.RequestFrame();
        }
    }

    void RenameField(Gui gui)
    {
        var field = gui.TextInput(ref newTitle, grabFocus: true, id: PanelId + "/rename").ExpandWidth();
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        if (field.Submitted)
        {
            CommitRename();
            gui.RequestFrame();
        }
        else if (gui.Input.IsKeyPressed(KeyboardKey.Escape))
        {
            renaming = null;
            gui.RequestFrame();
        }
    }

    void StartRename(ChatThread thread)
    {
        renaming = thread;
        newTitle = thread.Title;
    }

    void CommitRename()
    {
        if (renaming is { } thread && newTitle.Trim().Length > 0)
        {
            model.Service.Rename(thread, newTitle);
        }

        renaming = null;
    }

    void OptionsMenu(ContextMenuBuilder menu)
    {
        var thread = model.Current;
        menu.Item(T(L("Rename chat…")), () =>
            {
                model.View = ChatView.Conversation;
                StartRename(thread!);
            }, thread is not null)
            .Item(thread is { Settled: true } ? T(L("Reopen chat")) : T(L("Settle chat")),
                () => ToggleSettled(thread!), thread is not null)
            .Item(T(L("Delete chat…")), () => deleting = thread, thread is not null)
            .Separator()
            .Item(T(L("Attach current file")), model.AttachActiveFile, model.ActiveFile is not null)
            .Item(T(L("Refresh agents")), () => model.Refresh(force: true));
    }

    void ToggleSettled(ChatThread thread)
    {
        if (thread.Settled)
        {
            model.Service.Reopen(thread);
        }
        else if (thread.State is ChatState.Working or ChatState.NeedsApproval)
        {
            settling = thread;
        }
        else
        {
            model.Service.Settle(thread);
        }
    }

    ChatThread? settling;

    void Dialogs(Gui gui)
    {
        if (deleting is { } doomed)
        {
            var busy = doomed.State is ChatState.Working or ChatState.NeedsApproval;
            Confirm(gui, T(L("Delete chat")),
                (busy ? T(L("The agent still works in this chat. ")) : string.Empty)
                + DeleteQuestion(doomed) + "\n" + model.TitleOf(doomed),
                T(L("Delete")), "delete", ref deleting, () => model.Delete(doomed));
        }

        if (settling is { } busyThread)
        {
            Confirm(gui, T(L("Settle chat")),
                T(L("The agent still works in this chat. Stop it and settle the chat?")), T(L("Stop and settle")),
                "settle", ref settling, () => model.Service.Settle(busyThread));
        }
    }

    // The agent's own copy goes too, or the chat would come back under History.
    string DeleteQuestion(ChatThread thread) =>
        thread.SessionId is not null && model.Service.Provider(thread.ProviderId)
            ?.Provider is { History: not null } agent
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
                T(L("Delete the chat and its history, here and in {0}? This cannot be undone.")), agent.Name)
            : T(L("Delete the chat and its history? This cannot be undone."));

    void Confirm(Gui gui, string title, string question, string verb, string key, ref ChatThread? target,
        Action confirmed)
    {
        var open = true;
        var done = false;
        gui.Dialog(ref open, title, () => ChatUi.Note(gui, question, Theme.Ink), () =>
        {
            if (gui.Button(verb, classes: ["primary"], id: $"{PanelId}/{key}Confirm"))
            {
                confirmed();
                done = true;
            }

            if (gui.Button(T(L("Cancel")), id: $"{PanelId}/{key}Cancel"))
            {
                done = true;
            }
        }, id: $"{PanelId}/{key}Dialog").Width(Theme.Scale(420f));
        if (!open || done)
        {
            target = null;
            gui.RequestFrame();
        }
    }

    /// <summary>Opens a link of agent text: a web page or folder outside, a file in the editor.</summary>
    void OpenLink(string target)
    {
        if (LinkOf(target) is { } link)
        {
            Open(link);
        }
        else
        {
            var failed = T(L("{0} could not be opened."));
            model.Notify(string.Format(System.Globalization.CultureInfo.CurrentCulture, failed, target),
                StatusKind.Error);
        }
    }

    // The whole text as a link, else as a file or folder that exists.
    ConsoleLink? LinkOf(string target)
    {
        if (ConsoleLinks.Find(target, model.Folder) is [{ Start: 0 } found, ..] && found.Length == target.Length)
        {
            return found;
        }

        return PathLink(target);
    }

    ConsoleLink? PathLink(string target)
    {
        var path = Path.IsPathRooted(target) ? target : Path.Combine(model.Folder, target);
        return File.Exists(path) || Directory.Exists(path) ? new(0, target.Length, path, 0, 0) : null;
    }

    void Open(ConsoleLink link)
    {
        if (link.IsUrl || Directory.Exists(link.Target))
        {
            if (!openExternal(link.Target))
            {
                model.Notify(T(L("The link could not be opened.")), StatusKind.Error);
            }
        }
        else if (opener is not null && opening is not { IsCompleted: false })
        {
            opening = opener.OpenAsync(link.Target, link.Line, link.Column);
        }
    }

    void CompleteOpen()
    {
        if (opening is not { IsCompleted: true } completed)
        {
            return;
        }

        opening = null;
        try
        {
            if (!completed.GetAwaiter().GetResult())
            {
                model.Notify(T(L("The file could not be opened.")), StatusKind.Error);
            }
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Opening a file from the chat failed");
            model.Notify(error.Message, StatusKind.Error);
        }
    }
}
