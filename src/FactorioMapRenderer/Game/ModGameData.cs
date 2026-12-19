using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FactorioMapRenderer.Game;

/// <summary>
/// Names, icons and graphics of the mods a save uses. The bundled game data only knows the game itself; what its mods
/// add is exported from their own files when a save with them is rendered, and kept for the next time.
/// </summary>
public static class ModGameData
{
    /// <summary>Raised when the export changes, so that what an older version kept is made again.</summary>
    private const int ExportVersion = 1;

    /// <summary>
    /// The game data with what these mods add. Runs the game once for the mods' prototypes unless that was done before;
    /// when something goes wrong the map is drawn without the mods' pictures, as boxes in their map colours.
    /// </summary>
    public static GameData Extend(GameData known, FactorioInstallation game, string binary, ModSet mods, string cacheDirectory, Action<string> log)
    {
        if (mods.Mods.Count == 0)
        {
            return known;
        }
        string root = Path.Combine(cacheDirectory, "modgamedata"), target = Path.Combine(root, Key(known, game, mods));
        try
        {
            if (!File.Exists(Path.Combine(target, GameData.DataFileName)))
            {
                log($"Exporting names, icons and graphics of {mods.Mods.Count} mod{(mods.Mods.Count == 1 ? "" : "s")}");
                string work = Path.Combine(cacheDirectory, "run-mods"), partial = target + ".partial";
                string dumpFile = FactorioRunner.DumpData(game, binary, mods, work, log);
                var dump = JsonNode.Parse(File.ReadAllText(dumpFile))!.AsObject();
                using (var files = new GameFiles(game.DataDirectory, mods.Mods))
                {
                    GameData.Write(dump, files, game, partial, new ModFilter(known, mods.Mods.Select(m => m.Info.Name)), log);
                }
                Directory.Delete(work, recursive: true);
                // only the mods of the save that is shown are kept: large mods have large graphics
                foreach (string old in Directory.EnumerateDirectories(root).Where(d => d != partial))
                {
                    Directory.Delete(old, recursive: true);
                }
                Directory.Move(partial, target);
            }
            return GameData.Load(target, _ => { }) is { } data ? known.With(data) : known;
        }
        catch (Exception ex) when (ex is FactorioRunException or InvalidOperationException or InvalidDataException or IOException or JsonException or UnauthorizedAccessException)
        {
            log($"  The mods' names and graphics could not be read ({ex.Message}); their buildings are shown in their map colours.");
            return known;
        }
    }

    /// <summary>Names the export after all it depends on: the game, the mods' files and the settings they ran with.</summary>
    private static string Key(GameData known, FactorioInstallation game, ModSet mods)
    {
        var text = new StringBuilder().Append(ExportVersion).Append('|').Append(known.GameVersion).Append('|').Append(game.VersionText).Append('|').Append(game.HasGraphics);
        foreach (var mod in mods.Mods.OrderBy(m => m.Info.Name, StringComparer.Ordinal))
        {
            long size = File.Exists(mod.Path) ? new FileInfo(mod.Path).Length : 0;
            text.Append('|').Append(mod.Info.Name).Append(' ').Append(mod.Info.Version).Append(' ').Append(size).Append(' ').Append(File.GetLastWriteTimeUtc(mod.Path).Ticks);
        }
        text.Append('|').Append(Convert.ToHexString(mods.StartupSettings ?? []));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }
}

/// <summary>
/// Tells which prototypes of a modded game to export: those the game data at hand does not know, and those of the
/// game that a mod gives pictures of its own.
/// </summary>
internal sealed class ModFilter(GameData known, IEnumerable<string> mods)
{
    private readonly string[] _prefixes = mods.Select(m => $"__{m}__/").ToArray();

    /// <summary>The game data at hand: stands in for the game's own icons, which the headless server lacks.</summary>
    public GameData Known { get; } = known;

    /// <param name="kind">"entity", "item", "tile" … as the game data files them.</param>
    public bool Wants(string kind, string id, JsonNode prototype) => !Known.Has(kind, id) || NamesModFile(prototype);

    /// <summary>Whether any text in the prototype is the path of a file in one of the mods.</summary>
    private bool NamesModFile(JsonNode? node) => node switch
    {
        JsonObject o => o.Any(p => NamesModFile(p.Value)),
        JsonArray a => a.Any(NamesModFile),
        JsonValue v => v.TryGetValue(out string? text) && text.StartsWith("__", StringComparison.Ordinal)
            && _prefixes.Any(p => text.StartsWith(p, StringComparison.Ordinal)),
        _ => false,
    };
}
