namespace Gaya.TextEditor.Tests;

/// <summary>The glob syntax of the protocol, matched against file paths.</summary>
public sealed class GlobPatternTests
{
    static bool Matches(string pattern, string path, bool ignoreCase = false) =>
        GlobPattern.Parse(pattern, ignoreCase)!.IsMatch(path);

    [Theory]
    [InlineData("**/*.cs", "/work/a.cs", true)]
    [InlineData("**/*.cs", "/work/src/deep/a.cs", true)]
    [InlineData("**/*.cs", "a.cs", true)]
    [InlineData("**/*.cs", "/work/a.csx", false)]
    [InlineData("**/*.cs", "/work/a.cs/b.txt", false)]
    [InlineData("/work/*.cs", "/work/a.cs", true)]
    [InlineData("/work/*.cs", "/work/src/a.cs", false)]
    [InlineData("/work/**", "/work/src/a.cs", true)]
    [InlineData("/work/**", "/other/a.cs", false)]
    [InlineData("/work/**/a.cs", "/work/a.cs", true)]
    [InlineData("/work/**/a.cs", "/work/x/y/a.cs", true)]
    [InlineData("/work/**/a.cs", "/work/x/b.cs", false)]
    [InlineData("**/?.cs", "/work/a.cs", true)]
    [InlineData("**/?.cs", "/work/ab.cs", false)]
    [InlineData("**/?.cs", "/work/a/.cs", false)]
    [InlineData("**/*.{cs,csproj}", "/work/a.csproj", true)]
    [InlineData("**/*.{cs,csproj}", "/work/a.cs", true)]
    [InlineData("**/*.{cs,csproj}", "/work/a.vb", false)]
    [InlineData("**/{src/**/*.cs,*.sln}", "/work/src/x/a.cs", true)]
    [InlineData("**/{src/**/*.cs,*.sln}", "/work/a.sln", true)]
    [InlineData("**/{src/**/*.cs,*.sln}", "/work/a.cs", false)]
    [InlineData("**/[abc].cs", "/work/b.cs", true)]
    [InlineData("**/[abc].cs", "/work/d.cs", false)]
    [InlineData("**/[a-c].cs", "/work/b.cs", true)]
    [InlineData("**/[!a-c].cs", "/work/d.cs", true)]
    [InlineData("**/[!a-c].cs", "/work/b.cs", false)]
    [InlineData("**/[]a].cs", "/work/].cs", true)]
    [InlineData("**/a[.cs", "/work/a[.cs", true)]
    [InlineData("**/a{.cs", "/work/a{.cs", true)]
    [InlineData("**/a+b(1).cs", "/work/a+b(1).cs", true)]
    [InlineData("**/a+b(1).cs", "/work/aab(1).cs", false)]
    [InlineData("*.cs", "/work/src/a.cs", true)]
    [InlineData("*.cs", "/work/src/a.vb", false)]
    [InlineData("**/*.cs", @"C:\work\src\a.cs", true)]
    [InlineData("C:/work/**", @"C:\work\src\a.cs", true)]
    public void APathMatchesTheGlobAsTheProtocolDefines(string pattern, string path, bool expected) =>
        Assert.Equal(expected, Matches(pattern, path));

    [Fact]
    public void CaseMattersUnlessTheFileSystemIgnoresIt()
    {
        Assert.False(Matches("**/*.CS", "/work/a.cs"));
        Assert.True(Matches("**/*.CS", "/work/a.cs", ignoreCase: true));
    }
}
