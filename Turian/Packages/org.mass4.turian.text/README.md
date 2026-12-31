# World text

Draws the text of `WorldTextComponent` labels. The component and its layout are part of the engine; this brick turns the text into the image the renderer shows, with Skia, from project font assets or system font families.

Add it to `Bricks/manifest.json` when a scene or script uses world text:

```json
"org.mass4.turian.text": "builtin:org.mass4.turian.text"
```

Without it the labels stay invisible and the game logs which brick is missing. It is separate from the renderer because Skia adds about 13 MB to a game. The in-game UI brick has its own text and does not need this one.

A server build profile leaves the brick out.

## Build

Sources are under `Source~/Turian.Engine.Text`. The solution build copies the library into `Precast~/lib`. Another font engine can take its place: implement `ITextRasterizer` in a brick and declare it with `[assembly: TextRasterizer(typeof(...))]`.
