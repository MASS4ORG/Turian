using System.Numerics;
using SkiaSharp;

namespace Gaya.TextEditor.Tests;

/// <summary>Runs whole frames, build and render, against a scripted keyboard and mouse without a window.</summary>
public sealed class HeadlessGui : IDisposable
{
    readonly SKSurface surface;

    public HeadlessGui(int width = 900, int height = 600)
    {
        surface = SKSurface.Create(new SKImageInfo(width, height));
        Input = new ScriptedInput();
        Gui = new SizedGui(width, height) { Input = Input };
    }

    public ScriptedInput Input { get; }

    public Gui Gui { get; }

    public void Frame(Action<Gui> draw)
    {
        Gui.Time.Update(0.016);
        Gui.SetStage(Pass.Pass1Build);
        Gui.BeginFrame(surface.Canvas);
        draw(Gui);
        Gui.CalculateLayout();
        Gui.SetStage(Pass.Pass2Render);
        draw(Gui);
        Gui.Render();
        Gui.EndFrame();
        Input.NewFrame();
    }

    /// <summary>The first node, in drawing order, whose id ends with a suffix.</summary>
    public LayoutNode? Find(string idSuffix) => Find(Gui.RootNode, idSuffix);

    public Vector2 CenterOf(string idSuffix)
    {
        var rect = Find(idSuffix)?.Rect ?? throw new InvalidOperationException($"No node ends with {idSuffix}.");
        return new Vector2(rect.X + rect.W / 2f, rect.Y + rect.H / 2f);
    }

    /// <summary>Presses and releases the left button over a node, over two frames.</summary>
    public void Click(Action<Gui> draw, string idSuffix)
    {
        Input.MoveTo(CenterOf(idSuffix));
        Input.Press(MouseButton.Left);
        Frame(draw);
        Input.Release(MouseButton.Left);
        Frame(draw);
    }

    public void Dispose() => surface.Dispose();

    static LayoutNode? Find(LayoutNode? node, string idSuffix)
    {
        if (node is null)
        {
            return null;
        }

        if (node.Id.EndsWith(idSuffix, StringComparison.Ordinal))
        {
            return node;
        }

        foreach (var child in node.Children)
        {
            if (Find(child, idSuffix) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    sealed class SizedGui(float width, float height) : Gui
    {
        public override Rect ScreenRect => new(0, 0, width, height);
    }

    /// <summary>A keyboard and mouse a test presses keys and buttons on; each press lasts one frame.</summary>
    public sealed class ScriptedInput : IInputHandler
    {
        readonly HashSet<KeyboardKey> pressed = [];
        readonly HashSet<MouseButton> down = [];
        readonly HashSet<MouseButton> clicked = [];
        string typed = string.Empty;
        string clipboard = string.Empty;
        Vector2 previous;

        public bool IsAnyKeyDown => pressed.Count > 0;

        public Vector2 MouseDelta => MousePosition - previous;

        public Vector2 MousePosition { get; private set; }

        public float MouseWheelDelta => 0f;

        public Vector2 PrevMousePosition => previous;

        public void MoveTo(Vector2 position) => MousePosition = position;

        public void Press(MouseButton button)
        {
            down.Add(button);
            clicked.Add(button);
        }

        public void Release(MouseButton button) => down.Remove(button);

        public void PressKey(KeyboardKey key) => pressed.Add(key);

        public void Type(string text) => typed += text;

        public void NewFrame()
        {
            pressed.Clear();
            clicked.Clear();
            typed = string.Empty;
            previous = MousePosition;
        }

        public bool IsKeyPressed(KeyboardKey keyboardKey) => pressed.Contains(keyboardKey);

        public bool IsKeyDown(KeyboardKey keyboardKey) => pressed.Contains(keyboardKey);

        public bool IsKeyUp(KeyboardKey keyboardKey) => !pressed.Contains(keyboardKey);

        public bool IsMouseButtonPressed(MouseButton button) => clicked.Contains(button);

        public bool IsMouseButtonDown(MouseButton button) => down.Contains(button);

        public bool IsMouseButtonUp(MouseButton button) => !down.Contains(button);

        public string GetTypedCharacters() => typed;

        public string GetClipboardText() => clipboard;

        public void SetClipboardText(string text) => clipboard = text;
    }
}
