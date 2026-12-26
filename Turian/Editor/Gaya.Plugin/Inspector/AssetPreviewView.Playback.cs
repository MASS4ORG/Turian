namespace Gaya.Plugin.Turian;

/// <summary>The clip picker, play button, scrub slider and time under the preview of an animated model.</summary>
sealed partial class AssetPreviewView
{
    ModelAnimationPreview? playback;
    int? pendingClip;

    string T(string source) => text.T(source);

    void Advance(Gui gui)
    {
        if (playback is not { IsPlaying: true })
        {
            return;
        }

        // A frame after an idle stretch reports the whole stretch.
        playback.Advance(MathF.Min(gui.Time.DeltaTime, 0.1f));
        gui.RequestFrame();
    }

    void DrawPlayback(Gui gui)
    {
        if (playback is not { } state)
        {
            return;
        }

        if (state.ClipNames.Count > 1)
        {
            DrawClipPicker(gui, state);
        }

        var theme = ThemeTokens.Current;
        using (gui.Node(-1, theme.Scale(theme.RowHeight), "inspector/asset/preview/playback").ExpandWidth()
                   .Direction(Axis.Horizontal).Gap(theme.Scale(4f)).AlignContentY(0.5f).Enter())
        {
            if (SceneToolbar.Button(gui, string.Empty, state.IsPlaying ? Icons.PlayPause : Icons.PlayStart, "play",
                    state.IsPlaying ? T("Pause") : T("Play"), false, 24f, idPrefix: "inspector/asset/preview/"))
            {
                state.Toggle();
                gui.RequestFrame();
            }

            Scrubber(gui, state);

            using (gui.Node().Enter())
            {
                gui.DrawText(string.Format(CultureInfo.CurrentCulture, T("{0} / {1} s"),
                    state.Time.ToString("0.00", CultureInfo.CurrentCulture),
                    state.Duration.ToString("0.00", CultureInfo.CurrentCulture)), theme.Text(11f), theme.InkDim);
            }
        }
    }

    void Scrubber(Gui gui, ModelAnimationPreview state)
    {
        var height = ThemeTokens.Current.Scale(20f);

        // Its own node, so the tooltip does not cover the play button.
        using (gui.Node(-1, height).ExpandWidth().Enter())
        {
            var time = state.Time;
            var slider = gui.Slider(ref time, 0f, MathF.Max(state.Duration, 0.001f), 0f, showValue: false,
                id: "inspector/asset/preview/time");
            slider.Width(Size.Expand()).Height(height);
            gui.Tooltip(gui.CurrentNode, T("Animation time"));
            if (slider.Changed)
            {
                state.Seek(time);
                gui.RequestFrame();
            }
        }
    }

    void DrawClipPicker(Gui gui, ModelAnimationPreview state)
    {
        var theme = ThemeTokens.Current;
        var next = gui.Pass == Pass.Pass2Render && pendingClip is { } picked ? picked : state.Selected;
        gui.Dropdown([.. state.ClipNames], ref next, placeholder: T("Animation clip"),
                id: "inspector/asset/preview/clip")
            .ExpandWidth().Height(theme.Scale(theme.RowHeight));
        if (gui.Pass == Pass.Pass1Build)
        {
            pendingClip = next;
            return;
        }

        pendingClip = null;
        if (next >= 0 && next != state.Selected)
        {
            state.Select(next);
            gui.RequestFrame();
        }
    }
}
