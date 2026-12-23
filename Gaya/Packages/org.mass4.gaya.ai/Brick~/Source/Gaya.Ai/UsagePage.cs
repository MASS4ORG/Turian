using System.Globalization;

namespace Gaya.Ai;

/// <summary>Plan limits of each agent, and the tokens and cost counted by the chat.</summary>
sealed class UsagePage(ChatModel model)
{
    const string Id = ChatPanel.PanelId + "/usagePage";
    const double WarningAt = 80;

    int range = 1;
    int group;

    static ThemeTokens Theme => ThemeTokens.Current;

    string T(string source) => model.T(source);

    public void Refresh() => model.Refresh(force: false);

    public void Render(Gui gui)
    {
        using (gui.Node(-1, -1, Id).Expand().Enter())
        {
            gui.ScrollY();
            using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Gap)).Enter())
            {
                Limits(gui);
                Counted(gui);
            }
        }
    }

    void Heading(Gui gui, string text) =>
        gui.DrawText(text, ChatUi.BodySize, Theme.Ink, centerInRect: false);

    void Limits(Gui gui)
    {
        using (gui.Node(-1, Theme.Scale(24f)).ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Scale(Theme.Spacing)).AlignContentY(0.5f).Enter())
        {
            using (gui.Node().ExpandWidth().ExpandHeight().AlignContentY(0.5f).Enter())
            {
                Heading(gui, T(L("Limits")));
            }

            var refreshing = model.Agents.Any(static a => a.Refreshing);
            if (ChatUi.IconButton(gui, Icons.Refresh, T(L("Refresh")), Id + "/refresh", !refreshing))
            {
                model.Refresh(force: true);
                gui.RequestFrame();
            }
        }

        foreach (var agent in model.Agents.Where(static a => a.Status?.Availability == AgentAvailability.Ready))
        {
            Agent(gui, agent);
        }
    }

    void Agent(Gui gui, ProviderState agent)
    {
        var id = $"{Id}/limits/{agent.Provider.Id}";
        using (gui.Node(-1, -1, id).ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(4f))
                   .Padding(Theme.Scale(8f)).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRect(gui.CurrentNode.Rect, Theme.Field, Theme.Scale(Theme.Radius + 2f));
            }

            using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(Theme.Scale(6f)).AlignContentY(0.5f)
                       .Enter())
            {
                ChatUi.Logo(gui, agent.Provider, id + "/logo");
                ChatUi.Note(gui, agent.Status?.Plan ?? agent.Provider.Name, Theme.Ink);
            }

            if (agent.Quota is not { Windows.Count: > 0 } quota)
            {
                ChatUi.Note(gui, T(L("Limits not reported")));
                return;
            }

            foreach (var window in quota.Windows)
            {
                Window(gui, window, $"{id}/{window.Name}");
            }

            ChatUi.Note(gui, string.Format(CultureInfo.CurrentCulture, T(L("Read {0}")),
                ChatText.Age(quota.ReadAt, DateTimeOffset.Now, T)), Theme.InkFaint);
        }
    }

    void Window(Gui gui, QuotaWindow window, string id)
    {
        var color = window.UsedPercent >= WarningAt ? Theme.Warning : Theme.Accent;
        var reset = window.ResetsAt is { } at
            ? string.Format(CultureInfo.CurrentCulture, T(L("resets {0:ddd HH:mm}")), at.ToLocalTime())
            : string.Empty;
        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(Theme.Scale(8f)).Enter())
        {
            using (gui.Node().ExpandWidth().Enter())
            {
                ChatUi.Note(gui, window.Name);
            }

            gui.DrawText(string.Format(CultureInfo.CurrentCulture, "{0:0}%", window.UsedPercent), ChatUi.SmallSize,
                window.UsedPercent >= WarningAt ? Theme.Warning : Theme.Ink, centerInRect: false);
        }

        using (gui.Node(-1, Theme.Scale(6f), id).ExpandWidth().Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                var rect = gui.CurrentNode.Rect;
                var used = (float)Math.Clamp(window.UsedPercent / 100d, 0d, 1d);
                gui.DrawRect(rect, Theme.Border, Theme.Scale(3f));
                gui.DrawRect(new Rect(rect.X, rect.Y, rect.W * used, rect.H), color, Theme.Scale(3f));
            }
        }

        if (reset.Length > 0)
        {
            ChatUi.Note(gui, reset);
        }
    }

    void Counted(Gui gui)
    {
        Heading(gui, T(L("Tokens and cost")));
        range = Choice(gui, "range", range, [T(L("Today")), T(L("7 days")), T(L("30 days")), T(L("All"))]);
        group = Choice(gui, "group", group, [T(L("By agent")), T(L("By model")), T(L("By day"))]);
        var sums = model.Service.Usage.Query((UsageRange)range, (UsageGroup)group);
        if (sums.Count == 0)
        {
            return;
        }

        if ((UsageGroup)group == UsageGroup.Day)
        {
            Chart(gui, sums);
        }

        Line(gui, Id + "/head", string.Empty, T(L("Input")), T(L("Cached")), T(L("Output")), T(L("Cost")),
            Theme.InkDim);
        for (var i = 0; i < sums.Count; i++)
        {
            var usage = sums[i].Usage;
            Line(gui, $"{Id}/row{i}", Label(sums[i].Key), ChatText.Tokens(usage.Input),
                ChatText.Tokens(usage.CachedInput), ChatText.Tokens(usage.Output),
                usage.CostUsd is { } cost ? ChatText.Cost(cost) : "—", Theme.Ink);
        }

        if (model.Agents.Any(static a => a.Status?.Plan is not null))
        {
            ChatUi.Note(gui, T(L("Cost is an estimate at API prices; a subscription is not billed per token.")),
                Theme.InkFaint);
        }
    }

    string Label(string key)
    {
        if ((UsageGroup)group == UsageGroup.Day)
        {
            return key;
        }

        var slash = key.IndexOf('/', StringComparison.Ordinal);
        var id = slash < 0 ? key : key[..slash];
        var name = model.Service.Provider(id)?.Provider.Name ?? id;
        return slash < 0 ? name : $"{name} · {key[(slash + 1)..]}";
    }

    static void Line(Gui gui, string id, string label, string input, string cached, string output, string cost,
        Color color)
    {
        using (gui.Node(-1, -1, id).ExpandWidth().Direction(Axis.Vertical).Enter())
        {
            if (label.Length > 0)
            {
                ChatUi.Note(gui, label, color);
            }

            using (gui.Node(-1, Theme.Scale(16f)).ExpandWidth().Direction(Axis.Horizontal).Gap(Theme.Scale(4f))
                       .Enter())
            {
                foreach (var value in (ReadOnlySpan<string>)[input, cached, output, cost])
                {
                    using (gui.Node().ExpandWidth().ExpandHeight().Direction(Axis.Horizontal).AlignContent(1f, 0.5f)
                               .Enter())
                    {
                        gui.ClipContent();
                        gui.DrawText(value, ChatUi.SmallSize, color, centerInRect: false);
                    }
                }
            }
        }
    }

    // Equal parts of the width, so every choice stays reachable in a narrow dock.
    static int Choice(Gui gui, string key, int chosen, IReadOnlyList<string> names)
    {
        using (gui.Node(-1, Theme.Scale(24f)).ExpandWidth().Direction(Axis.Horizontal).Gap(Theme.Scale(2f)).Enter())
        {
            for (var i = 0; i < names.Count; i++)
            {
                if (gui.Button(names[i], classes: i == chosen ? ["primary"] : null, id: $"{Id}/{key}/{i}")
                    .ExpandWidth().Clicked)
                {
                    chosen = i;
                    gui.RequestFrame();
                }
            }
        }

        return chosen;
    }

    // Tokens per day, oldest left.
    static void Chart(Gui gui, IReadOnlyList<UsageSum> days)
    {
        var shown = days.Take(30).Reverse().ToList();
        var most = Math.Max(1L, shown.Max(static d => d.Usage.Total));
        using (gui.Node(-1, Theme.Scale(80f), Id + "/chart").ExpandWidth().Enter())
        {
            if (gui.Pass != Pass.Pass2Render)
            {
                return;
            }

            var rect = gui.CurrentNode.Rect;
            var slot = Math.Min(rect.W / shown.Count, Theme.Scale(40f));
            for (var i = 0; i < shown.Count; i++)
            {
                var height = Math.Max(1f, rect.H * shown[i].Usage.Total / most);
                gui.DrawRect(new Rect(rect.X + i * slot, rect.Y + rect.H - height, Math.Max(1f, slot - 2f), height),
                    Theme.Accent, Theme.Scale(2f));
            }
        }
    }
}
