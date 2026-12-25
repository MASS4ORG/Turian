namespace Gaya.Terminal.Tests;

/// <summary>Screens and theme colors the tests share.</summary>
static class Screens
{
    public static readonly TerminalColors Colors = new(
        new Rgb(200, 200, 200),
        new Rgb(10, 10, 10),
        new Rgb(255, 0, 255),
        [.. Enumerable.Range(0, 16).Select(static i => new Rgb((byte)i, 100, 50))]);

    public static TerminalScreen Create(int columns = 20, int rows = 4, params string[] writes)
    {
        var screen = new TerminalScreen(columns, rows, 1000, Colors);
        foreach (var write in writes)
        {
            screen.Feed(write);
        }

        return screen;
    }

    public static void Feed(this TerminalScreen screen, string text) =>
        screen.Write(System.Text.Encoding.UTF8.GetBytes(text));

    public static string Text(this TerminalFrame frame) =>
        string.Join('\n', frame.Rows.Select(static row => row.Text)).TrimEnd('\n');

    public static string Ascii(byte[] bytes) => System.Text.Encoding.UTF8.GetString(bytes);
}
