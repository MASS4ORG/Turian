namespace Gaya.Ai;

/// <summary>
/// The list of conversations: active, settled and the ones only an agent knows, by project with the open one first,
/// newest first, with a filter.
/// </summary>
public sealed partial class ChatPanel
{
    int chatsTab;
    string filter = string.Empty;
    ChatThread? menuThread;
    bool threadMenuOpen;

    void Chats(Gui gui)
    {
        var active = model.Service.Active;
        var settled = model.Service.Settled;
        var history = model.Service.History(model.Workspace);
        if (active.Count + settled.Count + history.Count == 0)
        {
            HistoryErrors(gui);
            return;
        }

        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Spacing)).Enter())
        {
            gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(Theme.Scale(24f)));
            Content[] tabs =
            [
                $"{T(L("Active"))} {active.Count}", $"{T(L("Settled"))} {settled.Count}",
                $"{T(L("History"))} {history.Count}",
            ];
            if (gui.TabBar(ref chatsTab, tabs, id: PanelId + "/tabs").Changed)
            {
                gui.RequestFrame();
            }

            ChatUi.Low(gui.TextInput(ref filter, T(L("Filter")), id: PanelId + "/filter").ExpandWidth());
        }

        var threads = (chatsTab switch { 0 => active, 1 => settled, _ => history })
            .Where(t => filter.Length == 0 || model.TitleOf(t).Contains(filter, StringComparison.OrdinalIgnoreCase)
                || t.WorkingDirectory.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .GroupBy(static t => t.WorkingDirectory, WorkspacePaths.Comparer)
            .OrderByDescending(g => WorkspacePaths.Comparer.Equals(g.Key, model.Workspace)).ToList();
        using (gui.Node(-1, -1, PanelId + "/list").Expand().Enter())
        {
            gui.ScrollY();
            using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(2f)).Enter())
            {
                foreach (var project in threads)
                {
                    ProjectHeader(gui, project.Key);
                    foreach (var thread in project)
                    {
                        ChatRow(gui, thread);
                    }
                }

                if (threads.Count == 0)
                {
                    ChatUi.Note(gui, filter.Length > 0 ? T(L("No chat matches the filter.")) : chatsTab switch
                    {
                        0 => T(L("No active chats. Look under Settled or History.")),
                        1 => T(L("No settled chats.")),
                        _ => T(L("The agents have no other chats of this project.")),
                    });
                }

                if (chatsTab == 2)
                {
                    HistoryErrors(gui);
                }
            }
        }

        if (menuThread is { } target)
        {
            gui.ContextMenu(ref threadMenuOpen, menu => ThreadMenu(menu, target), id: PanelId + "/threadMenu");
        }
    }

    void HistoryErrors(Gui gui)
    {
        foreach (var agent in model.Service.Providers.Where(static p => p.HistoryError is not null))
        {
            ChatUi.Note(gui, $"{agent.Provider.Name}: {agent.HistoryError}", Theme.Warning);
        }
    }

    static void ProjectHeader(Gui gui, string folder)
    {
        using (gui.Node(-1, Theme.Scale(22f), $"{PanelId}/project/{folder}").ExpandWidth()
                   .Padding(Theme.Scale(6f), 0).AlignContentY(0.5f).Enter())
        {
            gui.ClipContent();
            gui.DrawText(ChatUi.NameOf(folder), ChatUi.SmallSize, Theme.InkDim, centerInRect: false);
            gui.Tooltip(gui.CurrentNode, folder, maxWidth: Theme.Scale(360f), id: $"{PanelId}/projectTip/{folder}");
        }
    }

    void ThreadMenu(ContextMenuBuilder menu, ChatThread thread) => menu
        .Item(T(L("Open")), () => model.Open(thread))
        .Item(thread.Settled ? T(L("Reopen")) : T(L("Settle")), () => ToggleSettled(thread))
        .Separator()
        .Item(T(L("Rename…")), () =>
        {
            model.Open(thread);
            StartRename(thread);
        })
        .Item(T(L("Delete…")), () => deleting = thread);

    void ChatRow(Gui gui, ChatThread thread)
    {
        var id = $"{PanelId}/thread/{thread.Id:N}";
        using (gui.Node(-1, Theme.Scale(38f), id).ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Scale(Theme.Gap)).Padding(Theme.Scale(6f), Theme.Scale(2f)).AlignContentY(0.5f).Enter())
        {
            var row = gui.GetInteractable();
            var hot = row.OnHover();
            var (color, state) = StateOf(thread);
            RowBackground(gui, thread, hot);
            ChatUi.Logo(gui, model.Service.Provider(thread.ProviderId)?.Provider, id + "/logo", 18f);
            using (gui.Node().ExpandWidth().ExpandHeight().Direction(Axis.Vertical).AlignContentY(0.5f)
                       .Gap(Theme.Scale(2f)).Enter())
            {
                gui.ClipContent();
                gui.DrawText(model.TitleOf(thread), ChatUi.BodySize, Theme.Ink, centerInRect: false);
                gui.DrawText(Subtitle(thread, state), ChatUi.SmallSize, Theme.InkDim, centerInRect: false);
            }

            Dot(gui, color);
            if (RowButtons(gui, thread, id))
            {
                gui.RequestFrame();
            }
            else if (gui.Pass == Pass.Pass2Render && hot)
            {
                RowPress(gui, thread, row);
            }
        }
    }

    // Whether one of them was used.
    bool RowButtons(Gui gui, ChatThread thread, string id)
    {
        var settle = thread.Settled ? T(L("Reopen")) : T(L("Settle"));
        if (ChatUi.IconButton(gui, thread.Settled ? Icons.Refresh : Icons.Settle, settle, id + "/settle"))
        {
            ToggleSettled(thread);
            return true;
        }

        if (ChatUi.IconButton(gui, Icons.Delete, T(L("Delete…")), id + "/delete"))
        {
            deleting = thread;
            return true;
        }

        return false;
    }

    void RowBackground(Gui gui, ChatThread thread, bool hot)
    {
        if (gui.Pass == Pass.Pass2Render && (hot || thread == model.Current))
        {
            gui.DrawBackgroundRect(thread == model.Current ? Theme.AccentFill : Theme.Hover,
                Theme.Scale(Theme.Radius));
        }
    }

    static void Dot(Gui gui, Color? color)
    {
        using (gui.Node(Theme.Scale(10f), Theme.Scale(10f)).Enter())
        {
            if (color is { } dot && gui.Pass == Pass.Pass2Render)
            {
                var rect = gui.CurrentNode.Rect;
                gui.DrawRect(rect, dot, rect.W / 2);
            }
        }
    }

    // A right press opens the menu, a left one the conversation.
    void RowPress(Gui gui, ChatThread thread, InteractableElement row)
    {
        if (row.OnClick(MouseButton.Right))
        {
            (menuThread, threadMenuOpen) = (thread, true);
            gui.RequestFrame();
        }
        else if (row.OnClick() && !OverButton(gui))
        {
            model.Open(thread);
            gui.RequestFrame();
        }
    }

    static bool OverButton(Gui gui)
    {
        var rect = gui.CurrentNode.Rect;
        return gui.LocalMousePosition.X > rect.X + rect.W - Theme.Scale(66f);
    }

    (Color? Color, string Name) StateOf(ChatThread thread) => thread.State switch
    {
        ChatState.NeedsApproval => (Theme.Warning, T(L("needs approval"))),
        ChatState.Working => (Theme.Info, T(L("working"))),
        ChatState.Failed => (Theme.Error, T(L("failed"))),
        _ when thread.Unread => (Theme.Success, T(L("unread"))),
        _ => (null, string.Empty),
    };

    string Subtitle(ChatThread thread, string state)
    {
        var age = ChatText.Age(thread.Updated, DateTimeOffset.UtcNow, T);
        return state.Length > 0 ? $"{age}  ·  {state}" : age;
    }
}
