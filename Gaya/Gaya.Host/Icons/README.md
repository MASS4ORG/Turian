# Built-in icons

- `mono/`: Tabler Icons, filled where available and outline otherwise, MIT, Copyright (c) 2020-2026 Paweł Kuna. See `mono/LICENSE`.
- `providers/`: logos of AI providers from Lobe Icons, MIT, Copyright (c) 2023 LobeHub. See `providers/LICENSE`. The logos are trademarks of their owners and only name their products.
- The `Color` icon theme applies semantic colors to the Tabler monochrome icons.

The icons are embedded in `Gaya.Host`, written to the user's cache on first use and referenced by `Themes/gaya.icons.mono.pss` and `Themes/gaya.icons.color.pss`.

## File and folder icons

The explorer and the asset browser choose a file or folder icon the way a VS Code file icon theme does. An icon theme declares which icon ids belong to which names in a JSON file beside its sheet, named by a constant in the sheet:

```
@const icon-theme-id = "my.icons";
@const icon-associations = "my-icons.json";

icon#file\.csharp { src = url("csharp.svg"); }
```

```json
{
  "file": "asset.file",
  "folder": "asset.folder",
  "folderExpanded": "asset.folder-open",
  "rootFolder": "folder.root",
  "rootFolderExpanded": "folder.root",
  "fileNames": { "package.json": "file.npm" },
  "fileExtensions": { "cs": "file.csharp", "d.ts": "file.typescript" },
  "languageIds": { "csharp": "file.csharp" },
  "folderNames": { "src": "folder.src" },
  "folderNamesExpanded": { "src": "folder.src" }
}
```

Every value is the id of an `icon#id` rule, which can be a `glyph` or an image. Keys match without regard to case, and an extension key has no leading dot.

A file takes the first match of: its exact name in `fileNames`; its extensions in `fileExtensions`, longest first (`a.test.ts` tries `test.ts`, then `ts`; `.gitignore` is the extension `gitignore`); its language in `languageIds`, found from the extension or file name (`csharp`, `json`, `xml`, `markdown`, `ini`, `pss`, `plaintext`, `python`, `shellscript` and more); then `file`. A folder takes its name in `folderNamesExpanded` when open and then in `folderNames`; the workspace root takes `rootFolderExpanded` or `rootFolder`; every other folder takes `folderExpanded` when open and then `folder`.

A theme only lists what it changes: its entries replace the same keys in the built-in `gaya.icons.mono.json`, and a theme with no `icon-associations` keeps all of them. The file must sit in the sheet's folder, so the sheets of a brick's `Themes` folder and of `~/.gaya/themes` can ship one; a sheet registered from code cannot.

The Appearance > File Icons settings (user, workspace and personal scopes) map exact file names, extensions and folder names to icon ids above the theme. The ids can be any id the active theme defines, or ones the user defines in `~/.gaya/theme.user.pss`.
