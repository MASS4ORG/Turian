namespace Turian.Tests;

/// <summary>The scanner reads the message templates of logger calls, so Output can translate them when it draws them.</summary>
public sealed class ShellStringLogScanTests
{
    static ShellScan Scan(string code) => ShellStringScanner.ScanText(code, "Sample.cs");

    static string[] Logs(ShellScan scan) =>
        [.. scan.Sources.Where(static source => source.Kind == ShellStringKind.Log).Select(static source => source.Text)];

    /// <summary>Information and above, with an optional event id or exception first, on any receiver, and <c>Log(level, …)</c>.</summary>
    [Fact]
    public void InformationAndAboveAreExtractedOnAnyReceiver()
    {
        var scan = Scan("""
                        class C
                        {
                            void M(ILogger logger, Exception ex, EventId id)
                            {
                                logger.LogInformation("Opened {Count} file(s)", 1);
                                logger.LogWarning(ex, "Could not read {Path}", "p");
                                logger.LogError(id, ex, "Failed {Step}", 1);
                                Log.Logger.LogCritical("Gone {Why}");
                                logger?.LogInformation("Plain message");
                                logger.Log(LogLevel.Error, "Level {Name}", "n");
                                logger.Log(level, "Variable level {Name}", "n");
                            }
                        }
                        """);

        Assert.Equal(["Opened {Count} file(s)", "Could not read {Path}", "Failed {Step}", "Gone {Why}", "Plain message",
            "Level {Name}", "Variable level {Name}"], Logs(scan));
        Assert.Equal([5, 6, 7, 8, 9, 10, 11], scan.Sources.Select(static source => source.Line));
        Assert.Empty(scan.Unextractable);
    }

    /// <summary>Debug and Trace stay English, a literal split with <c>+</c> is one template, and a built one is left out.</summary>
    [Fact]
    public void DebugAndTraceAreSkippedAndConcatenationsJoined()
    {
        var scan = Scan("""
                        class C
                        {
                            void M(ILogger logger, string text)
                            {
                                logger.LogDebug("Debug {A}", 1);
                                logger.LogTrace("Trace {A}", 1);
                                logger.Log(LogLevel.Debug, "Debug level {A}", 1);
                                logger.LogWarning("First part, " + "second part {B}", 1);
                                logger.LogWarning(text);
                                logger.LogWarning($"Interpolated {text}");
                            }
                        }
                        """);

        Assert.Equal(["First part, second part {B}"], Logs(scan));
        Assert.Equal(["debug or trace", "debug or trace", "debug or trace", "not a literal", "not a literal"],
            scan.Skipped.Select(static site => site.Reason));
    }

    /// <summary>A template that only forwards text, or fills a message that is already text, is not a translatable key.</summary>
    [Fact]
    public void PassThroughTemplatesAreSkipped()
    {
        var scan = Scan("""
                        class C
                        {
                            void M(ILogger logger, string message)
                            {
                                logger.LogError("{Message}", message);
                                logger.Log(level, "{Line}", message);
                                logger.LogInformation("{Left}{Right} {0}", 1, 2, 3);
                                logger.LogInformation("{Left} and {Right}", 1, 2);
                            }
                        }
                        """);

        Assert.Equal(["{Left} and {Right}"], Logs(scan));
        Assert.Equal(["pass-through", "pass-through", "pass-through"], scan.Skipped.Select(static site => site.Reason));
    }

    /// <summary>
    /// A format specifier, alignment, destructuring or escaped brace cannot be an ICU key, so the call is reported with its
    /// location instead of being skipped.
    /// </summary>
    [Fact]
    public void TemplatesWithSpecifiersAreReportedUnextractable()
    {
        var scan = Scan("""
                        class C
                        {
                            void M(ILogger logger)
                            {
                                logger.LogInformation("Took {Elapsed:F1} ms", 1.5);
                                logger.LogInformation("Row {Id,-8} done", 1);
                                logger.LogInformation("Saved {@Entity}", 1);
                                logger.LogInformation("Literal {{braces}} here {Name}", 1);
                                logger.LogInformation("Unbalanced {Name here");
                                logger.LogInformation("Fine {Name}", 1);
                            }
                        }
                        """);

        Assert.Equal(["Fine {Name}"], Logs(scan));
        Assert.Equal(["format specifier or alignment", "format specifier or alignment", "destructuring", "escaped braces",
            "unbalanced braces"], scan.Unextractable.Select(static site => site.Reason));
        Assert.Equal([5, 6, 7, 8, 9], scan.Unextractable.Select(static site => site.Line));
    }

    /// <summary>The two kinds of site are scanned independently: shell strings only where allowed, logger calls only where they reach Output.</summary>
    [Fact]
    public void ShellStringsAndLogsCanBeScannedApart()
    {
        const string code = """
                            class C
                            {
                                void M(ILogger logger) { T("Shell"); logger.LogInformation("Logged {A}", 1); }
                            }
                            """;

        Assert.Equal(["Shell", "Logged {A}"], ShellStringScanner.ScanText(code, "C.cs").Sources.Select(static source => source.Text));
        Assert.Equal(["Logged {A}"], ShellStringScanner.ScanText(code, "C.cs", shellStrings: false).Sources.Select(static source => source.Text));
        Assert.Equal(["Shell"], ShellStringScanner.ScanText(code, "C.cs", logs: false).Sources.Select(static source => source.Text));
    }

    /// <summary>The repository scan reads the in-process roots, Engine.Core and the render brick among them, and none of the console tool's.</summary>
    [Fact]
    public void TheRepositoryScanCoversEveryInProcessRoot()
    {
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");
        var logs = scan.Sources.Where(static source => source.Kind == ShellStringKind.Log).ToArray();

        Assert.Contains(logs, static source => source is
        { Text: "Registered {Count}/{Total} user type(s) from manifest", File: "Turian/Engine/Core/Serialization/TypeRegistry.cs" });
        Assert.Contains(logs, static source => source is
        { Text: "Registered {Count}/{Total} user type(s) from manifest", File: "Turian/Editor/Core/Build/TypeManifest/UserCodeTypeManifest.cs" });
        Assert.Contains(logs, static source => source.File.StartsWith("Turian/Packages/", StringComparison.Ordinal));
        Assert.Contains(logs, static source => source.File.StartsWith("Gaya/Gaya.Host/", StringComparison.Ordinal));
        Assert.DoesNotContain(logs, static source => source.File.StartsWith(ShellStringScanner.ConsoleOnly, StringComparison.Ordinal));
        Assert.Contains(scan.Skipped, static site => site.Reason == "debug or trace");
        Assert.DoesNotContain(logs, static source => source.Text is "{Message}" or "{Line}");
    }
}
