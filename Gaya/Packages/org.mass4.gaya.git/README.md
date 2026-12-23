# Git

The source-control side of the Gaya Studio: the Source Control panel (changes, history, stashes, conflicts), the branch and worktree selector in the menu bar, and the `Git:` commands. It runs the `git` program installed on the machine.

The brick ships with Gaya and is on by default. Disable it in the Bricks panel; the studio then starts without any Git feature.

It references `Gaya.Sdk` only. Other bricks reach it through the interfaces it registers: `ICommittedFiles` and `IStagedFiles` give the versions a diff compares with, and `IWorkspaceFiles` lists the files Git does not ignore. It asks `IUnsavedDocuments` before it changes files on disk.

## Build

The sources are under `Brick~/Source/Gaya.Git`, the tests under `Brick~/Tests/Gaya.Git.Tests`. A build copies the plugin to `Brick~/Precast/studio`, where the studio loads it from.
