using Silk.NET.GLFW;

namespace Turian.Engine.Core;

/// <summary>Receives complete Unicode scalars from a GLFW window while preserving its existing callback.</summary>
sealed unsafe class GlfwTextInput : IDisposable
{
    readonly Glfw glfw = Glfw.GetApi();
    readonly WindowHandle* window;
    readonly GlfwCallbacks.CharCallback callback;
    readonly GlfwCallbacks.CharCallback previous;
    readonly Action<string> typed;

    /// <summary>Registers a Unicode text callback with the GLFW window.</summary>
    public GlfwTextInput(IView view, Action<string> typed)
    {
        window = (WindowHandle*)view.Handle;
        this.typed = typed;
        callback = OnChar;
        previous = glfw.SetCharCallback(window, callback);
    }

    void OnChar(WindowHandle* handle, uint value)
    {
        previous?.Invoke(handle, value);
        if (value <= 0x10ffff && value is not (>= 0xd800 and <= 0xdfff))
        {
            typed(char.ConvertFromUtf32((int)value));
        }
    }

    /// <inheritdoc />
    public void Dispose() => glfw.SetCharCallback(window, previous);
}
