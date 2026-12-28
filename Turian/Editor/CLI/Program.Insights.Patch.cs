namespace Turian.Editor.CLI;

public static partial class Program
{
    static Command PatchInsightsCommand()
    {
        var baseline = new Argument<string>("base-manifest");
        var current = new Argument<string>("current-manifest");
        var baseDir = new Option<string>("--base-dir") { Required = true };
        var currentDir = new Option<string>("--current-dir") { Required = true };
        var output = new Option<string>("--out") { Required = true };
        var catalogOutput = new Option<string?>("--catalog-out");
        var cmd = new Command("patch", "Generate a patch from two single-package releases")
        {
            baseline, current, baseDir, currentDir, output, catalogOutput
        };
        cmd.SetAction(result =>
        {
            var count = BuildPatchGenerator.Generate(BuildManifest.Load(result.GetValue(baseline)!),
                result.GetValue(baseDir)!, BuildManifest.Load(result.GetValue(current)!),
                result.GetValue(currentDir)!, result.GetValue(output)!, result.GetValue(catalogOutput));
            Console.WriteLine($"Wrote {count} patch asset(s).");
            return 0;
        });
        return cmd;
    }
}
