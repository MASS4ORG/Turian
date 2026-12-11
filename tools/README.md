# Tools

C# helpers; single-file tools use .NET 10 file-based apps. Run from the repository root:

| Tool | What it does |
|---|---|
| `dotnet run tools/crap.cs -- [--base main] [--max 15] [--all]` | CRAP scores of the methods changed since `--base` (working tree and untracked files included), from `.artifacts/tests/coverage.xml`. Exits 1 when one is over `--max`. Run `./build.sh Test` first. |
| `dotnet run tools/imgdiff.cs -- <expected.png> <actual.png> [--tolerance 2] [--out mask.png]` | Pixel comparison of two images: differing count, largest delta, bounding box, optional mask. Exits 1 when they differ. |
| `dotnet run tools/render-bench.cs -- <project> [--runs 3] [--frames 300]` | Runs headless play mode in Release several times and summarizes the median render time and per-frame allocations. |
| `dotnet run tools/slow-tests.cs -- [.artifacts/tests] [--top 15]` | Slowest tests and classes from a TRX report, with each test's start offset. Make one with `dotnet test --project Turian.Tests/Turian.Tests.csproj --report-xunit-trx --results-directory .artifacts/tests`. |
| `dotnet run --project tools/BrickRelease -- <command>` | Permanent CI tool: qualify/validate an exact archive, sign release metadata with the protected CI identity, or test an isolated consumer. Run without arguments for command syntax. Signing policy and setup live in the MASS4 wiki's `gaya-store` owner. |
| `dotnet run --project tools/ShellStrings -- <locale> [output] [--write-embedded]` | Writes a versioned `.l10n.json` translation table from every English string the code declares (`T`, `Localized`, the `L` marker and the listed attributes), the message templates of Information, Warning, Error and Critical logger calls that reach Output (Debug, Trace, pass-through and console-tool logs are left out; a template with a format specifier is reported) and the shell's form labels. Existing translations, notes and states are kept; new keys are untranslated. Without `output` the table goes to stdout; only `--write-embedded` replaces `Turian/Editor/Gaya.Plugin/Localization/<locale>.l10n.json`. `--template [output]` emits the source-only English table with keys and notes but no `translation` fields; without `output` it goes to stdout. The tool also reports stale and untranslated keys and the sites it cannot read. |

`imgdiff.cs` pulls SkiaSharp (the version Guinevere already uses) through a `#:package` directive.
