---
name: factorio-map-renderer
description: "How to work on FactorioMapRenderer - the export-mod pipeline (Factorio reads the save, control.lua writes script-output, World/ turns it into layers, Rendering/ draws SkiaSharp tiles), the Leaflet viewer, save sources (upload, folder, SSH, RCON), game data export, new Factorio versions, tests with synthetic exports or a real game, Docker image and release. Use for any task in the FactorioMapRenderer repo - a rendering bug, a new layer or marker, viewer/zoom performance, a new Factorio or Space Age version, RCON/SSH issues, or a user report."
argument-hint: "[task]"
---

# Factorio Map Renderer

## Pipeline - find where a change belongs

```
save .zip ─► Save/SaveHeader (version, mods)
          ─► Game/ModSet (which mods: folders, ModPortal), startup settings from the save
          ─► Game/FactorioRunner: Factorio --benchmark 1 tick + export mod (Assets/exporter)
          ─► Game/ModGameData (names, icons, sprites of the mods, --dump-data)
          ─► script-output files ─► World/ (MapModel, SurfaceMap, Layers: ground, entities, markers, statistics)
          ─► Rendering/TileRenderer (map-view colours, zoom levels up to FMR_MAX_ZOOM)
          ─► Rendering/HtmlExporter (+ .CloseUp for the game-graphics layers)
          ─► Serve/MapServer serves Assets/viewer (Leaflet) + tiles + /api/*
```

- Missing data on the map (a new entity type, a field) → `control.lua` must export it first, then `World/` reads it. The export format is the contract between the two: change both sides and the synthetic export in `tests/.../TestSupport/SyntheticExport.cs`.
- Shapes that depend on neighbours (belt curves and ends, pipe/heat pipe/wall shapes, machine ports and covers, reactor links): `links_of` in `control.lua` writes what the game says is connected, `World/EntityLinks.cs` parses it, `SurfaceMap.AddConnections` draws the pieces, `SpriteExport.Pieces` exports them. Never guess connections from neighbouring tiles. A new sprite variant needs a higher `GameData.FormatVersion`, a new `gamedata/` export (full game) and the `"format"` in the tests' fixtures. Not drawn yet: the links between cargo bays, and the covers on a heat exchanger's open heat connection.
- Wrong colours or shapes zoomed out → `TileRenderer` and `gamedata/gamedata.json` (map colours from the game).
- Game graphics zoomed in → `HtmlExporter.CloseUp.cs`, `Assets/viewer/closeup-*.js`, sprites in `gamedata/sprites`.
- Viewer behaviour, search, layers, links → `Assets/viewer/*.js`. Plain JS, no build step, nothing from other sites.
- Save sources, admin, RCON → `Serve/` (`SaveSource`, `SaveFetcher`, `RconClient`).

## A new Factorio version

0. Versions: `curl https://factorio.com/api/latest-releases`. Run the export of one large save with the old and the new headless server and diff `script-output/map-export`: `control.lua` wraps most reads in `pcall`, so an API change loses data silently.
1. Get the release's headless server number; update `FACTORIO_VERSION` in `src/FactorioMapRenderer/Dockerfile`.
2. With a Linux Factorio of that version in `basegame/`: `dotnet run --project src/FactorioMapRenderer -c Release -- --export-game-data --game basegame` to refresh `gamedata/`; update the version in `gamedata/README.md`.
3. Run the real-game tests with saves from the new version (`FMR_TEST_GAME`, `FMR_TEST_SAVES`), plus `dotnet test --solution FactorioMapRenderer.slnx`.
4. Raise the tested range ("up to 2.1.28") in README, CHANGELOG, the untested-version badge logic, and the Unraid template overview.

## Testing

- Unit/pipeline: `dotnet test --solution FactorioMapRenderer.slnx` - synthetic export through reading, layers, markers, tiles and page; RCON client against an in-process server.
- Real game: `basegame/` + `savegame/` (git-ignored) or `FMR_TEST_GAME` / `FMR_TEST_SAVES=a.zip;b.zip`; skipped when absent.
- Viewer: serve a map (`--serve 8000 -o output/map`), then `python tests/viewer/viewer-smoke.py http://localhost:8000/ <password>` (Playwright).
- Image: the CI smoke test steps (`docker-selfhosted` skill); `FMR_MAX_ZOOM=7` keeps CI fast.
- Performance: large saves take ~30 s in Factorio and ~1 min to draw. Measure before and after a rendering change on a big save and report the numbers.

## Settings and environment

`FMR_ADMIN_PASSWORD` (required, ≥ 8 chars), `FMR_MAX_ZOOM` (5-10, default 9), `FMR_DOWNLOAD_HEADLESS`, `PUID`/`PGID`, mounts `/data`, `/saves` (ro), `/game` (ro). A new one → entrypoint, compose, `.env.example`, README table, `docs/dockerhub.md`, Unraid template (both copies).

## Release

`<Version>` in the csproj, `CHANGELOG.md` `## x.y.z – YYYY-MM-DD` with `*` bullets written for visitors, commit `Release x.y.z: <summary>`, tag `vx.y.z`, push, GitHub release (the viewer's update check reads releases). Only on the user's go. Template change → unraid-templates after the image is out.

## VS Code

Tasks and launch config below: unchecked since 2026-11-06 (check paths and arguments against the repo before using them).

Extensions: csdevkit, containers, editorconfig, github-actions, playwright.

```jsonc
// tasks.json
{
  "version": "2.0.0",
  "tasks": [
    { "label": "build", "type": "process", "command": "dotnet", "args": ["build", "FactorioMapRenderer.slnx"], "group": { "kind": "build", "isDefault": true }, "problemMatcher": "$msCompile" },
    { "label": "test", "type": "process", "command": "dotnet", "args": ["test", "--solution", "FactorioMapRenderer.slnx"], "group": "test", "problemMatcher": "$msCompile" },
    { "label": "format", "type": "process", "command": "dotnet", "args": ["format", "FactorioMapRenderer.slnx"] },
    { "label": "docker: build", "type": "shell", "command": "docker build -f src/FactorioMapRenderer/Dockerfile -t fmr:dev ." }
  ]
}
```

```jsonc
// launch.json
{
  "version": "0.2.0",
  "configurations": [
    {
      "name": "Serve map (localhost:8000)",
      "type": "coreclr",
      "request": "launch",
      "preLaunchTask": "build",
      "program": "${workspaceFolder}/src/FactorioMapRenderer/bin/Debug/net10.0/FactorioMapRenderer.dll",
      "args": ["--serve", "8000", "-o", "output/map"],
      "cwd": "${workspaceFolder}",
      "console": "integratedTerminal"
    }
  ]
}
```

## After work: update memory

Run `memory-update`. From this repo, look especially for:
- export format changes and Factorio API findings (→ comments in `control.lua` and this skill's pipeline section);
- performance numbers before/after (→ CHANGELOG if users notice, project memory `type: project` otherwise);
- versions tested and what still needs a check with real saves or mods (→ `docs/todo.md`).
