# Conjinn

*Describe it, and it appears.* An AI build assistant for the Unity Editor, powered by your own Claude Code.

Chat with Claude **inside the Unity Editor**. Say *"make a player I can move with WASD"* and watch it appear in your scene: the GameObject, its color, its components, and the C# script, all built live.

> **Status: early prototype (v0.1).** Not yet tested in a real Unity Editor. Expect rough edges.

## Why

Claude Code can already build Unity projects, but most people don't know that, and setting it up through a terminal is a barrier. Conjinn puts a chat window right in the editor and does the wiring for you.

## Features

- **Chat window in the editor** (`Window → Conjinn → Chat`, or `Ctrl+Shift+K`).
- **Live scene building:** create, move, rename and delete GameObjects; add and configure components; color objects (Built-in, URP and HDRP).
- **Writes scripts and fixes its own compile errors**, then attaches them for you.
- **One Ctrl+Z undoes Claude's whole reply.**
- **Uses your own Claude account** through your Claude Code installation. No API key goes into Unity.
- **Safe by default:** Claude's file tools are read-only; every change goes through Unity's Undo system.

## Requirements

- Unity 2022.3 or newer
- [Claude Code](https://code.claude.com/docs) installed and signed in (run `claude` once in a terminal and log in)

## Install

In Unity: **Window → Package Manager → + → Add package from git URL…** and paste:

```
https://github.com/Wolvender/Conjinn.git?path=com.conjinn
```

(For local development: **Add package from disk…** and pick `com.conjinn/package.json`.)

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

## Contributing

Issues and pull requests are welcome. Ideas on the roadmap: screenshots so Claude can see the Scene view, prefab and asset tools, a nicer UI Toolkit chat, streaming text as it's written.

## Disclaimer

Conjinn is an independent community project. It is not made, endorsed or supported by Anthropic or Unity Technologies. "Claude" is a trademark of Anthropic; "Unity" is a trademark of Unity Technologies.

## License

MIT
