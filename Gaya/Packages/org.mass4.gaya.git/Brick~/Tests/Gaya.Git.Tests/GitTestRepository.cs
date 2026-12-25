namespace Gaya.Git.Tests;

/// <summary>A disposable repository in a temporary folder with its own local identity, so tests never touch a real one.</summary>
sealed class GitTestRepository : IDisposable
{
    /// <summary>The runner every test uses; the same one the product code runs.</summary>
    public static readonly GitRunner Runner = new();

    /// <summary>Creates the folder and runs <c>git init</c> with a main branch and local configuration.</summary>
    /// <param name="initialize">False leaves the folder a plain directory.</param>
    public GitTestRepository(bool initialize = true)
    {
        Root = Directory.CreateTempSubdirectory("gaya-git-").FullName;
        if (initialize)
        {
            Init().GetAwaiter().GetResult();
        }
    }

    /// <summary>The repository's folder as created; git may report the same folder with another spelling.</summary>
    public string Root { get; }

    /// <summary>Runs <c>git init</c> and the local configuration; used by tests that create the repository later.</summary>
    /// <returns>Completes when the repository exists.</returns>
    public async Task Init()
    {
        await Git("init", "--quiet", "--initial-branch=main");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.com");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.autocrlf", "false");
        await Git("config", "core.safecrlf", "false");
        var hooks = Path.Combine(Root, ".git", "fixture-hooks");
        Directory.CreateDirectory(hooks);
        await Git("config", "core.hooksPath", hooks);
    }

    /// <summary>The absolute path of a file in the repository.</summary>
    /// <param name="relative">The path relative to the root.</param>
    /// <returns>The path.</returns>
    public string PathOf(string relative) => Path.Combine(Root, relative);

    /// <summary>Writes a file, creating its folders.</summary>
    /// <param name="relative">The path relative to the root.</param>
    /// <param name="text">The content, written as given.</param>
    public void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(relative))!);
        File.WriteAllText(PathOf(relative), text);
    }

    /// <summary>Runs git in the repository and returns its output; a failure throws with git's message.</summary>
    /// <param name="arguments">The arguments after <c>git</c>.</param>
    /// <returns>Standard output.</returns>
    public async Task<string> Git(params string[] arguments)
    {
        var result = await Runner.RunAsync(Root, arguments, TestContext.Current.CancellationToken);
        return result.Succeeded ? result.Text : throw new InvalidOperationException(result.Message);
    }

    /// <summary>Stages everything and commits it.</summary>
    /// <param name="message">The commit message.</param>
    /// <returns>Completes when the commit exists.</returns>
    public async Task Commit(string message = "fixture")
    {
        await Git("add", "--all");
        await Git("commit", "--quiet", "--message", message);
    }

    /// <summary>Opens a client on this repository's folder as git reports it.</summary>
    /// <returns>The client.</returns>
    public async Task<GitClient> Client()
    {
        var found = await GitDiscoverer.DiscoverAsync(Runner, Root, TestContext.Current.CancellationToken);
        return new GitClient(Runner, found.Root!);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Windows cannot delete a folder a git process still runs in, and a model's last refresh may be finishing.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                TestFiles.Delete(Root);
                return;
            }
            catch (IOException) when (attempt < 100)
            {
                Thread.Sleep(100);
            }
        }
    }
}
