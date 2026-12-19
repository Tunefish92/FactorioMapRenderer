# Open items

Newest last.

## 1. Mod portal download with a real login

**Status:** released in 0.2.0, not yet checked with a real login · **Reported:** 2026-12-19

Tested against a stand-in for the portal; the real one was only asked with a wrong login, which it refused as expected.

**Done when** a save's missing mod is downloaded into `map-data/mods/` with a real user name and token.

## 2. Unraid template for 0.2.0

**Status:** open · **Reported:** 2026-12-19

`unraid/factorio-map-renderer.xml` has three new settings (Server Mods, Mod Portal User, Mod Portal Token).

- [ ] Copy it unchanged to `templates/` in unraid-templates

**Done when** both files are identical on GitHub.

## 3. Links between cargo bays

**Status:** open · **Reported:** 2026-12-19

Cargo bays, landing pads and platform hubs are drawn next to each other without the pieces that join them
(`graphics_set.connections.tileset`). The covers on a heat exchanger without a heat pipe are missing too.

**Done when** a hub with bays looks joined close up, as in the game.
