# Browser demo (GitHub Pages)

The playable demo at https://kaichan1224.github.io/GameMind/ is built from the three package samples plus the files in this folder:

- `Assets/Demo/DemoMenu.cs`: buttons that switch between the samples, a GitHub link, and the `?scene=Gomoku|CommandBattle|Poker` URL parameter.
- `Assets/Editor/BuildDemo.cs`: a WebGL build (IL2CPP) with gzip and decompression fallback, because GitHub Pages cannot set `Content-Encoding`.

To rebuild:
1. Create a Unity 6 project.
2. Add the package (`"com.gamemind.core": "file:<repo>/Packages/com.gamemind.core"`).
3. Copy `Packages/com.gamemind.core/Samples~/*` to `Assets/Samples/GameMind/`.
4. Copy this folder's `Assets` into the project.
5. Run:

```bash
GAMEMIND_DEMO_OUT=<out> Unity -batchmode -nographics -projectPath <project> -executeMethod BuildDemo.WebGL -quit
```

Publish the output to the `gh-pages` branch.
