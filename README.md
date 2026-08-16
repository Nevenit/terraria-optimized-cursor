# Optimized Cursor

A [TerrariaModder](https://github.com/Inidar1/terraria-modder) mod that makes the
cursor move at your **monitor's refresh rate** instead of the game's FPS.
Inspired by the tModLoader [Optimized Cursor](https://steamcommunity.com/sharedfiles/filedetails/?id=2904526508) mod.

> **Linux only.** This mod uses FNA's SDL3 bindings, which only exist in the
> native Linux/macOS build of Terraria 1.4.5. The Windows build runs on XNA and
> would need a Win32 cursor backend (contributions welcome).

Terraria draws its cursor as part of the game frame, so at low or capped FPS the
cursor feels laggy. This mod hides the software cursor and installs an **OS
hardware cursor** built from Terraria's own cursor art (colors, border, scale and
smart-cursor state all match your settings). The compositor moves a hardware
cursor independently of the game loop, so it stays perfectly smooth — with zero
per-frame rendering cost (the cursor image is only rebuilt when your settings
change).

## Automatic vanilla fallback

The software cursor is used whenever hardware rendering can't reproduce it:

- Gamepad cursor
- Rainbow cursor buff
- Camera / capture mode
- (cursor hides while dragging the menu sun/moon, like vanilla)

## Config (F6)

- **Enabled** — toggle the hardware cursor.
- **Animate color pulse** — vanilla's cursor color gently pulses; matching that
  requires rebuilding the hardware cursor every frame. Off by default (steady
  color at your chosen cursor color).

## Multiplayer

Client-only. Safe to use anywhere.

## Requirements

- Terraria 1.4.5 — native Linux build (FNA + SDL3)
- [TerrariaModder Core](https://github.com/Inidar1/terraria-modder) ≥ 0.2.0,
  running under system mono (see that repo for Linux setup)
- To build: `mono` and `csc` (mono-roslyn)

## Installing

Copy `manifest.json` and a built `OptimizedCursor.dll` into
`<Terraria>/TerrariaModder/mods/optimized-cursor/`.

## Building

`./build.sh` — compiles against the local Linux (FNA) Terraria install and
deploys into `TerrariaModder/mods/optimized-cursor/`. Edit the `T=` path at the
top if your Terraria lives somewhere other than the default Steam library.
This source uses FNA's `SDL3.SDL` bindings directly, so it builds against the
Linux/FNA game assemblies (not the Windows XNA GAC references the upstream mod
template uses). `ReLogic.dll` is extracted from your own `Terraria.exe` at
build time and is never committed.

## How alignment is guaranteed

A hardware cursor sits at the OS pointer position, so it only lines up with
in-game clicks when the game's backbuffer matches the window size 1:1. Run the
game at your monitor's native resolution (windowed or borderless fullscreen).
At any other resolution the mod detects the mismatch and falls back to the
vanilla cursor so clicks always land where the cursor points.

## License

MIT
