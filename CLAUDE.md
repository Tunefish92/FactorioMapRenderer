# Factorio Map Renderer

Self-hosted web app (one Docker container) that renders a Factorio save into a zoomable map of every planet and space platform, with the game's map colours zoomed out and the game's own graphics zoomed in. Public, MIT. Saves from Factorio 1.0 up to 2.1.28 (tested).

## How it works (the one thing to know first)

The renderer does not decode `level.dat`. It starts Factorio (headless server in the image, or a mounted game) with the save as a one-tick benchmark plus its own export mod (`Assets/exporter/control.lua`, `info.json`); the mod writes surfaces, entities, tiles, players, statistics to `script-output`; the renderer reads that and draws tiles with SkiaSharp. The save is never written.

## Layout

- `src/FactorioMapRenderer/` - `Save/` (save header), `Game/` (find/run Factorio, headless download, game data export), `World/` (export → layers, markers), `Rendering/` (tiles, viewer export), `Serve/` (HTTP server, admin login, folder/SSH sources, RCON), `Assets/` (export mod, viewer JS/CSS, bundled Leaflet 1.9.4)
- `tests/FactorioMapRenderer.Tests/` - xUnit v3; synthetic exports in `TestSupport/`
- `tests/viewer/viewer-smoke.py` - Playwright click-through of a served map
- `gamedata/` - icons, names, colours exported from Factorio (`--export-game-data`); matches `FACTORIO_VERSION` in the Dockerfile
- `unraid/factorio-map-renderer.xml` - identical copy of the template in unraid-templates
- `src/FactorioMapRenderer/Assets/viewer/update.js` - the viewer's update check against GitHub releases (unchecked since 2026-11-06)
- `src/FactorioMapRenderer/Dockerfile` - build from the repo root with `-f` (unchecked since 2026-11-06)

## Commands

```bash
dotnet build FactorioMapRenderer.slnx
dotnet test --solution FactorioMapRenderer.slnx          # xUnit v3 on Microsoft.Testing.Platform
dotnet test --solution FactorioMapRenderer.slnx --filter-class "*SaveHeaderTests"   # one class (xUnit v3 filter syntax, not --filter); unchecked since 2026-11-06
dotnet run --project src/FactorioMapRenderer -c Release -- --serve 8000 -o output/map   # no password on localhost
python tests/viewer/viewer-smoke.py http://localhost:8000/ [admin password]
dotnet format FactorioMapRenderer.slnx                   # code-quality
dotnet format FactorioMapRenderer.slnx --verify-no-changes       # format check
npx prettier --check "src/*/Assets/viewer/*.{js,css,html}"        # viewer (fix: --write); unchecked since 2026-11-06
cp admin.env.example admin.env && docker compose up -d --build
```

Real-game tests need a Linux Factorio in `basegame/` (or `FMR_TEST_GAME`) and saves in `savegame/` (or `FMR_TEST_SAVES=a.zip;b.zip`); both folders are git-ignored and must stay out of commits.

On a PC with only a newer .NET runtime (the CachyOS dev PC has .NET 11), set `DOTNET_ROLL_FORWARD=Major` for tests and runs. Always pass `--game` there: without it the renderer looks into the Steam folders.

## Rules

- Factorio refuses to start when any enabled mod is for another major version or lacks a required mod: every mod goes through `ModSet.Resolve`, which leaves such mods out. The map must be drawn without a bad mod, never fail.
- The bundled `gamedata/` knows only the game. Mods' names and graphics are exported at render time (`ModGameData`, cached in `cache/modgamedata/`); the headless server has no graphics, so `ModFilter` mode skips sprites with a missing picture.
- Visitors only see the map; anything that chooses, fetches or refreshes a save, and the RCON console, needs the admin password. State-changing requests need the `X-Map-Renderer: 1` header (CI checks the 401).
- The page loads nothing from other sites: no CDNs, fonts and Leaflet are bundled.
- The server talks only to GitHub releases (update check), factorio.com (headless server download when `FMR_DOWNLOAD_HEADLESS` is on) and mods.factorio.com (only with `FMR_MOD_PORTAL_USER`/`_TOKEN` set; never log the token or the download address). Nothing about the user's save is sent. (unchecked since 2026-11-06)
- `SkiaSharp` and `SkiaSharp.NativeAssets.Linux.NoDependencies` always on the same version.
- `xunit.v3` + `xunit.runner.visualstudio` + `Microsoft.NET.Test.Sdk` move together; tests run on Microsoft.Testing.Platform (`global.json`), so CI and docs use `dotnet test --solution`. (unchecked since 2026-11-06)
- Leaflet stays on the vendored 1.9.4 (`Assets/leaflet/`, version in the `leaflet.js` header): Leaflet 2.x is a rewrite (ESM, no global `L`), so moving means porting the viewer JS, not swapping the file. (unchecked since 2026-11-06)
- The Factorio headless server is amd64 only: on arm64 the headless download can't run and the image works only with a game mounted at `/game`. Keep it that way when changing the Dockerfile's `factorio` stage, and point ARM users there. (unchecked since 2026-11-06)
- The entrypoint creates every subfolder of `/data` (`mods/`, `home/`) before handing it to `PUID:PGID`; a folder made afterwards stays root's (the `mods/` bug of 0.1.x). (unchecked since 2026-11-06)
- `Assets/**` and `CHANGELOG.md` are embedded resources (`LogicalName="Assets/..."`): a new file under `Assets/` is picked up automatically, a file the app reads from elsewhere needs its own `EmbeddedResource` entry. (unchecked since 2026-11-06)
- `InvariantGlobalization` is on: numbers in files and protocols are always culture-invariant. (unchecked since 2026-11-06)
- Never format `Assets/leaflet/` (vendored) or `gamedata/*.json` (exported from the game).
- A save Factorio is still writing (`*.tmp.zip`) is never taken as the newest save.
- Never commit users' saves; build synthetic test data instead.
- Supported version range is stated in README, CHANGELOG and the Unraid template: update all three together.
- British spelling in user-facing text (colours, licence).
- Every method gets a `/// <summary>`; braces on every block (code-quality skill).

## CI

`.github/workflows/ci.yml` runs on pushes and pull requests to `main`, tags `v*` and by hand: build + test → Docker build + smoke test → on tags a multi-arch image (amd64 + arm64) to GHCR and, when `DOCKERHUB_USERNAME`/`DOCKERHUB_TOKEN` are set, Docker Hub. A push to `main` (or "Run workflow" on `main`) only refreshes the Docker Hub description; "Run workflow" on a release tag republishes that image. (unchecked since 2026-11-06)

- A red run without a change of ours: the Factorio headless download in the Dockerfile may have changed or vanished.

## Release

Branches: `main` only, small commits (a short-lived `feature/`/`fix/` branch for risky work). A push to `main` publishes no image (only tags do).

Version in `src/FactorioMapRenderer/FactorioMapRenderer.csproj`; `CHANGELOG.md` section `## x.y.z – YYYY-MM-DD` (embedded, shown to visitors after an update); commit `Release x.y.z: <summary>`, tag `vx.y.z`; CI publishes amd64 + arm64 to GHCR (+ Docker Hub). Details: `factorio-map-renderer` and `release` skills.

## Memory

- Open work: `docs/todo.md` (create on first use). Lasting rules: this file. Corrections, decisions and state of work: project memory `~/.claude/memory/projects/FactorioMapRenderer/`.
- Shared for every repo: `~/.claude/CLAUDE.md`, global memory `~/.claude/memory/global/`, shared skills `~/.claude/skills/` (all from the `_Skills/` base; see its README). Project memory is Claude's auto memory, pointed there by `autoMemoryDirectory` in the git-ignored `.claude/settings.local.json`.
- After every task: run `/memory-update`.
