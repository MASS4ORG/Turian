# Turian

![Turian logo](docs/turian-logo.webp)

[![CI](https://github.com/MASS4ORG/Turian/actions/workflows/build-and-test.yml/badge.svg)](https://github.com/MASS4ORG/Turian/actions/workflows/build-and-test.yml)
[![Release](https://img.shields.io/github/v/release/MASS4ORG/Turian)](https://github.com/MASS4ORG/Turian/releases/latest)
[![License: MPL-2.0](https://img.shields.io/github/license/MASS4ORG/Turian)](docs/LICENSE.md)
[![Discord](https://img.shields.io/discord/1104509879269457982?label=Discord&logo=discord&logoColor=white)](https://discord.gg/uVmtZwkzfs)

**Turian** is a component-based 3D game engine, fully in **.NET/C#**, with a Unity-style workflow. Its editor, Turian Studio, is built on the [Gaya](Gaya/) platform and drawn with [Guinevere](https://github.com/MASS4ORG/Guinevere).

- **[Site & documentation](https://turian.mass4.org)**
- **[Releases](https://github.com/MASS4ORG/Turian/releases)**
- **[Issues](https://github.com/MASS4ORG/Turian/issues)** and **[Milestones](https://github.com/MASS4ORG/Turian/milestones)**
- **[Discord](https://discord.gg/uVmtZwkzfs)**, **[Matrix](https://matrix.to/#/#mass4:matrix.org)** and **[Mastodon](https://fosstodon.org/@turian)**

![Turian Studio](docs/turian-studio-overview.webp)
![Bistro](docs/turian-demo.webp)
![Sponza](docs/turian-studio-play-mode.webp)
![Gaya Editor](docs/gaya-editor.webp)
![Turian Animation](docs/turian-studio-animation.webp)
![Turian UI Editor](docs/turian-studio-ui.webp)

## Features

### Engine
- Node/component scene graph, prefabs, data assets and stable, rename-proof serialization.
- Input actions
- Localization
- in-game UI with style sheets
- **OAP** (Open Asset Package) format for shipping game content.

### Rendering
- **Vulkan** renderer
- Metal-roughness materials
- Point and directional lights.
- Modular render systems for PBR meshes, gizmos, and screen-space and world-space UI.
- 3D Model formats: 
    - **glTF 2.0** is native
    - imports FBX and OBJ.

### Terminal CLI
- **`turian-cli`**: create, compile, export, play and diagnose projects headlessly, and a container image (`ghcr.io/mass4org/turian-cli`) for your own CI/CD.

### Turian Studio

- In-editor **Play Mode** 
- Hot-swap while the editor runs.
- "Build & Run" and one-click **Export** to a standalone, self-contained executable.
- Themes
- Localization
- Customizable keyboard shortcuts.

## Install

Turian Studio and the CLI compile your game's C# scripts, so they need the **[.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)**. Download from the [latest release](https://github.com/MASS4ORG/Turian/releases/latest).

| Platform | Package | Notes |
| --- | --- | --- |
| Windows | `Turian-<version>-win-x64-setup.exe` | Per-user install, no admin rights. Adds `turian-studio` and `turian-cli` to your `PATH` and a Start menu entry. |
| Debian / Ubuntu | `turian-common_…deb`, `turian-cli_…deb`, `turian-studio_…deb` | `sudo apt install ./turian-*.deb` installs both tools into `/usr/bin`. |
| Linux (other) | `Turian-<version>-linux-x64.zip` | Extract into an empty folder and add its `Gaya` directory to your `PATH`. |

**Gaya**, the text editor without the game engine, is a separate download for Windows and Linux: `Gaya-<version>-<rid>.zip`. It needs no .NET; extract it and run `gaya`.

Exported games are self-contained: players do not need .NET installed.

## Quick start

```sh
turian-cli new MyGame          # scaffold a project with a starter scene
turian-studio --project MyGame # open it in the editor
turian-cli export MyGame       # build a standalone game into MyGame/Output
```

The same steps are available in Studio: **File → New Project…**, **Project → Export**. See [Getting started](docs/Getting-started.md) for a walkthrough, and [Building from source](docs/Building-from-source.md) to work on the engine itself.

## Contributing

Contributions are welcome. Read the [contributing guidelines](docs/CONTRIBUTING.md) before opening a pull request.

## Supporting the project

Turian is an independent project. If you find it valuable, consider supporting its development on [Patreon](https://www.patreon.com/c/MASS4) or [Ko-fi](https://ko-fi.com/mass4).

## License

Turian is licensed under the [Mozilla Public License 2.0](docs/LICENSE.md), the same license as **Firefox**. Games you make with Turian are yours, under any license you choose; only changes to the engine's own files are shared back. See the [license page](https://turian.mass4.org/docs/about/license/) for details.
