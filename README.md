# Conjinn

*Describe it, and it appears.* An AI build assistant for the Unity Editor, powered by your own Claude Code.

Chat with Claude **inside the Unity Editor**. Say *"make a player I can move with WASD"* and watch it appear in your scene: the GameObject, its color, its components, and the C# script, all built live.

> **Status: early prototype (v0.1).** Working in Unity 6.6 and 6.7 on Windows. Blender modeling is brand new and so far only lightly tested. Other versions and macOS/Linux are untested so far. Expect rough edges, and please report what you find.

## Why

Claude Code can already build Unity projects, but most people don't know that, and setting it up through a terminal is a barrier. Conjinn puts a chat window right in the editor and does the wiring for you.

## Demo

<!-- TODO: replace with real screenshots/GIFs; put files in docs/ -->
*Screenshots and a short clip are coming. Try it yourself in five minutes with the quick start below.*

Example prompts to try:

- *"Make a player I can move with WASD."*
- *"Make a low-poly crate in Blender."*
- *"Model a realistic longsword in Blender: silver blade, dark gold guard, faint cyan rune glow."*

## Features

- **Chat window in the editor:** open it from `Tools → Conjinn → Open Chat` (also under `Window → Conjinn → Chat`, or press `Ctrl+Shift+K`).
- **Live scene building:** create, move, rename and delete GameObjects; add and configure components; color objects (Built-in, URP and HDRP).
- **Models in Blender for you:** ask for a custom 3D model *and say it should be made in Blender*. Conjinn runs Blender hidden in the background, so you never open it, and the model lands in your scene. See [Modeling with Blender](#modeling-with-blender).
- **Writes scripts and fixes its own compile errors**, then attaches them for you.
- **One Ctrl+Z undoes Claude's whole reply.**
- **Uses your own Claude account** through your Claude Code installation. No API key goes into Unity.
- **Knows your preferences:** your `CLAUDE.md` instructions (personal and in the Unity project) apply here too, just like in Claude Code.
- **Safe by default:** Claude's file tools are read-only; every change goes through Unity's Undo system.

## Quick start (about 5 minutes)

You need:
- **Unity** (tested on 6.6 and 6.7; 2022.3 or newer should work)
- **A paid Claude plan: Pro or higher** (Pro, Max, Ultra, Team or Enterprise). The free Claude plan doesn't include Claude Code. Alternatively, sign Claude Code in with a pay-as-you-go [Claude Console](https://platform.claude.com) account.
- **Git** (for installing from GitHub; see step 2)

### 1. Install Claude Code (once per computer)

Claude Code is Anthropic's command-line app. Conjinn uses it so that Claude runs on your own account.

- **Windows:** press Start, type **PowerShell**, open it, and paste:
  ```
  irm https://claude.ai/install.ps1 | iex
  ```
- **macOS / Linux:** open **Terminal** and paste:
  ```
  curl -fsSL https://claude.ai/install.sh | bash
  ```

Then type `claude`, press Enter, and sign in with your Claude account in the browser window that opens. You can close the terminal afterwards.
(Stuck? See the [official install guide](https://code.claude.com/docs/en/setup).)

### 2. Add Conjinn to your Unity project

1. In Unity, open **Window → Package Manager**.
2. Click **+** (top left) → **Add package from git URL…**
3. Paste this and click **Add**:
   ```
   https://github.com/Wolvender/Conjinn.git?path=com.conjinn
   ```

> If Unity says it can't find Git, install [Git](https://git-scm.com/downloads) and restart Unity. Or [download the ZIP](https://github.com/Wolvender/Conjinn/archive/refs/heads/main.zip), unzip it, and use **+ → Add package from disk…** to pick `com.conjinn/package.json`.

### 3. Start building

Open **Tools → Conjinn → Open Chat** (or press **Ctrl+Shift+K**) and type something like:

> make a red cube called Player and put it on a floor

Changes appear in your scene right away. Press **Ctrl+Z** once to undo everything from Claude's last reply.

If Claude Code isn't installed yet, the Conjinn window shows these setup steps for you, including a button to copy the install command.

### Costs

Conjinn itself is free. It needs a Claude Pro plan or higher (or a Claude Console account), and Claude's work counts toward that plan's usage limits, the same as using Claude Code directly.
## Modeling with Blender

Conjinn can build custom 3D models (not just cubes and spheres) with [Blender](https://www.blender.org/), which is free. Claude writes a Blender Python script, runs Blender hidden in the background, exports an FBX, imports it into your project under `Assets/` and places it in the open scene. You never have to open Blender.

**Important: say "in Blender" in your prompt.** Without it, Claude will build from Unity primitives (cubes, spheres, ...) instead. For example:

> model a low-poly crate in Blender and put it in the scene

> make a stylised heart pickup in Blender

Tips:
- Mention the shape and style you want (low-poly, stylised, ...). Simple objects work best.
- If Blender's script fails, Claude sees the error and retries by itself.
- Materials carry over: colors, metallic, roughness, glow (emission) and image textures. They are extracted next to the model as editable `.mat` files in a `Materials` folder. Fully metallic, very smooth surfaces mirror their surroundings, so they can look see-through against an empty sky; add a room or a skybox, or ask for slightly rougher metal.
- Glow is emission only. For a real halo, add a Bloom effect to your scene.
- The result is a normal FBX in `Assets/` (default `Assets/Models/`), and one Ctrl+Z removes it from the scene again.

Setup: install Blender (official installer or Steam). Conjinn finds it automatically, including in Steam libraries on other drives. If it can't, set **Blender path** in the Conjinn window's settings. Tested with Blender 5.3 on Windows.

## How it works

```
Chat window ──runs──▶ claude -p (your Claude Code, your login)
                          │ calls tools over MCP (localhost only)
                          ▼
             MCP server inside the Unity Editor ──▶ scene, components, scripts (with Undo)
```

- Each message runs one `claude -p --output-format stream-json` turn and resumes the same conversation (`--resume`).
- The editor hosts a small MCP server on `127.0.0.1` with a random secret in its URL, so other programs and web pages can't control your editor.
- While Claude works, Unity's script reloading is paused so the connection doesn't drop. Scripts Claude writes are compiled and checked during the turn, and attached right after it.

## Tools Claude can use

| Tool | What it does |
|---|---|
| `get_scene_hierarchy` | Lists objects, paths, components |
| `create_gameobject` | Empty or primitive, with parent, position, rotation, scale |
| `modify_gameobject` | Rename, re-parent, transform, activate |
| `delete_gameobject` | Delete with children |
| `get_components` | Components and their editable properties |
| `add_component` / `remove_component` | Built-in or your own scripts |
| `set_component_properties` | Numbers, bools, enums, vectors, colors, references |
| `set_color` | Creates a material in the right shader for your pipeline |
| `create_script` / `wait_for_compilation` | Write C# and get compiler errors back |
| `read_console` | Recent Console logs and errors |
| `save_scene` | Save open scenes |
| `blender_create_model` | Models an object with a Blender Python script (Blender runs hidden), imports the FBX and places it in the scene |

## Contributing

Issues and pull requests are welcome. Ideas on the roadmap: screenshots so Claude can see the Scene view, prefab and asset tools, a nicer UI Toolkit chat, streaming text as it's written.

## Disclaimer

Conjinn is an independent community project. It is not made, endorsed or supported by Anthropic or Unity Technologies. "Claude" is a trademark of Anthropic; "Unity" is a trademark of Unity Technologies.

## License

MIT
