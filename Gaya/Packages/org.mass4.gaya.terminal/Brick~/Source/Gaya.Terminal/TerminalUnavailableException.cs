namespace Gaya.Terminal;

/// <summary>A terminal cannot be created because libghostty-vt is missing or refused to work.</summary>
public sealed class TerminalUnavailableException : Exception
{
    /// <summary>Reports that no reason is known.</summary>
    public TerminalUnavailableException()
    {
    }

    /// <summary>Reports <paramref name="message"/>, a sentence the UI can show.</summary>
    public TerminalUnavailableException(string message) : base(message)
    {
    }

    /// <summary>Reports <paramref name="message"/> caused by <paramref name="inner"/>.</summary>
    public TerminalUnavailableException(string message, Exception inner) : base(message, inner)
    {
    }
}
