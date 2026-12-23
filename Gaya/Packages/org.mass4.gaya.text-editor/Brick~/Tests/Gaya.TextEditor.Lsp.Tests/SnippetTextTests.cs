namespace Gaya.TextEditor.Lsp.Tests;

public sealed class SnippetTextTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("foo($1)$0", "foo()")]
    [InlineData("foo(${1:int a}, ${2:int b})", "foo(int a, int b)")]
    [InlineData("${1:outer ${2:inner}} end", "outer inner end")]
    [InlineData("${1|first,second,third|}", "first")]
    [InlineData("$TM_FILENAME_BASE.cs", ".cs")]
    [InlineData("${name:fallback}", "fallback")]
    [InlineData("${name}", "")]
    [InlineData("cost: \\$5 \\} \\\\", "cost: $5 } \\")]
    [InlineData("a $ b", "a $ b")]
    [InlineData("trailing $", "trailing $")]
    [InlineData("${1|a", "a")]
    [InlineData("${12}", "")]
    public void ASnippetBecomesPlainText(string snippet, string expected) =>
        Assert.Equal(expected, SnippetText.Strip(snippet));
}
