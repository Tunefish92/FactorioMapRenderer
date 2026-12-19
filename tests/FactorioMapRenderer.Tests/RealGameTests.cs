using FactorioMapRenderer.Game;
using FactorioMapRenderer.Save;
using FactorioMapRenderer.Tests.TestSupport;
using FactorioMapRenderer.World;

namespace FactorioMapRenderer.Tests;

/// <summary>
/// The export mod in a real game: needs a Factorio for Linux (FMR_TEST_GAME, or the one in basegame/) and a
/// real save (FMR_TEST_SAVES, or the ones in savegame/). Skipped without them.
/// </summary>
public sealed class RealGameTests
{
    [Fact]
    public void The_game_exports_every_surface_of_a_save()
    {
        var saves = TestFiles.RealSaves();
        if (TestFiles.Game() is not { } gameDirectory || FactorioInstallation.TryOpen(gameDirectory) is not { Binary: not null } game || saves.Count == 0)
        {
            Assert.Skip("Needs a Factorio for Linux and a save: set FMR_TEST_GAME and FMR_TEST_SAVES.");
            return;
        }
        string work = TestFiles.TempDirectory();
        try
        {
            var header = SaveHeader.Read(saves[0]);
            if (header.GameVersion > game.Version)
                Assert.Skip($"The save ({header.GameVersionText}) is newer than the game ({game.VersionText}).");
            string binary = game.PrepareBinary(Path.Combine(work, "cache"));
            string exported = FactorioRunner.Export(game, binary, saves[0], ModSet.Resolve(game, header, []), Path.Combine(work, "run"), _ => { });
            var export = MapExport.Read(exported, header, Path.GetFileName(saves[0]), null);

            Assert.NotEmpty(export.Surfaces);
            var main = export.Surfaces.OrderByDescending(s => s.Chunks.Count).First();
            Assert.NotEmpty(main.Chunks);
            Assert.NotEmpty(main.Tiles);
            Assert.All(main.Chunks.Values, tiles => Assert.Equal(1024, tiles.Length));
            Assert.NotEmpty(export.Forces);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>A mod whose building only exists with a startup setting that is off by default, in a save that has it on.</summary>
    [Fact]
    public void The_game_loads_a_save_with_its_mods_and_their_settings()
    {
        if (TestFiles.Game() is not { } gameDirectory || FactorioInstallation.TryOpen(gameDirectory) is not { Binary: not null } game)
        {
            Assert.Skip("Needs a Factorio for Linux: set FMR_TEST_GAME.");
            return;
        }
        string root = TestFiles.TempDirectory();
        try
        {
            string mods = Path.Combine(root, "mods"), write = Path.Combine(root, "write"), save = Path.Combine(root, "modded.zip");
            (string, byte[]) Lua(string path, string text) => (path, System.Text.Encoding.UTF8.GetBytes(text));
            string Settings(string value) => "data:extend({{type=\"bool-setting\",name=\"fmr-test-on\",setting_type=\"startup\",default_value=" + value + "}})";
            var files = new[]
            {
                Lua("data.lua", """
                    if settings.startup["fmr-test-on"].value then
                      local chest = table.deepcopy(data.raw.container["steel-chest"])
                      chest.name = "fmr-test-chest"
                      data:extend({chest})
                    end
                    """),
                Lua("control.lua", """
                    script.on_init(function()
                      game.surfaces[1].request_to_generate_chunks({0, 0}, 1)
                      game.surfaces[1].force_generate_chunk_requests()
                      game.surfaces[1].create_entity({name = "fmr-test-chest", position = {0.5, 0.5}, force = "player"})
                      -- a belt that curves, next to a pipe on each side of a pump and two heat pipes
                      local s = game.surfaces[1]
                      for _, e in pairs(s.find_entities_filtered({area = {{-2, 2}, {12, 12}}})) do e.destroy() end
                      local tiles = {}
                      for x = -2, 12 do for y = 2, 12 do tiles[#tiles + 1] = {name = "grass-1", position = {x, y}} end end
                      s.set_tiles(tiles)
                      for _, e in pairs({{"transport-belt", 0.5, 5.5, 4}, {"transport-belt", 1.5, 5.5, 0}, {"heat-pipe", 4.5, 5.5, 0}, {"heat-pipe", 4.5, 6.5, 0},
                        {"pipe", 7.5, 4.5, 0}, {"pump", 7.5, 6, 0}, {"pipe", 8.5, 5.5, 0}}) do
                        s.create_entity({name = e[1], position = {e[2], e[3]}, direction = e[4], force = "player"})
                      end
                    end)
                    """),
            };
            string version = game.Version.ToString(2);
            // the save is made with the setting on; the mod in the mods folder has it off by default
            SyntheticMods.Write(Path.Combine(write, "mods"), "fmr-test", "1.0.0", version, null, [.. files, Lua("settings.lua", Settings("true"))]);
            SyntheticMods.Write(mods, "fmr-test", "1.0.0", version, null, [.. files, Lua("settings.lua", Settings("false"))]);
            string config = Path.Combine(write, "config.ini");
            File.WriteAllText(config, $"[path]\nread-data={game.DataDirectory}\nwrite-data={write}\n");
            string binary = game.PrepareBinary(Path.Combine(root, "cache"));
            using (var create = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(binary,
                ["--config", config, "--mod-directory", Path.Combine(write, "mods"), "--create", save])
            { RedirectStandardOutput = true })!)
            {
                string output = create.StandardOutput.ReadToEnd();
                create.WaitForExit();
                Assert.True(create.ExitCode == 0, output);
            }

            var header = SaveHeader.Read(save);
            var set = ModSet.Resolve(game, header, [mods]);
            Assert.Empty(set.Missing);
            string exported = FactorioRunner.Export(game, binary, save, set, Path.Combine(root, "run"), _ => { });
            var export = MapExport.Read(exported, header, "modded.zip", null);
            Assert.Contains(export.Surfaces[0].Entities, e => export.Surfaces[0].Prototypes[e.Prototype].Name == "fmr-test-chest");

            // what is connected to what, as the game sees it: the pipe beside the pump is not
            string? Links(float x, float y) => export.Surfaces[0].Entities.Single(e => e.X == x && e.Y == y).Links;
            Assert.Equal("s", Links(0.5f, 5.5f));
            Assert.Equal("c3 e", Links(1.5f, 5.5f));
            Assert.Equal("m4", Links(4.5f, 5.5f));
            Assert.Equal("m4", Links(7.5f, 4.5f));
            Assert.Equal("m0", Links(8.5f, 5.5f));

            // and its name and icon reach the map's game data
            var data = ModGameData.Extend(GameData.Empty, game, binary, set, Path.Combine(root, "cache"), _ => { });
            Assert.NotSame(GameData.Empty, data);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
