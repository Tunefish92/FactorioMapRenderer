using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using FactorioMapRenderer.Save;

namespace FactorioMapRenderer.Game;

/// <summary>
/// Runs Factorio to read what a save holds. Factorio's level data is not documented and changes with every
/// version, so the game itself loads the save: as a one-tick benchmark, with the renderer's export mod added
/// to the mods the save was played with. The mod writes the map into script-output (see Assets/exporter);
/// the save is never written.
/// </summary>
public static class FactorioRunner
{
    public const string ExportMod = "factorio-map-renderer-export";

    /// <summary>Runs the save and returns the folder with the export (meta.json, one file per surface).</summary>
    /// <param name="workDirectory">Factorio's write-data folder for this run; emptied first.</param>
    /// <param name="mods">The mods to load the save with; its other mods' buildings are gone in the export.</param>
    public static string Export(FactorioInstallation game, string binary, string savePath, ModSet mods, string workDirectory, Action<string> log, Action<string, int>? progress = null, TimeSpan? timeout = null)
    {
        Prepare(game, workDirectory, mods, withExporter: true);
        string output = Path.Combine(workDirectory, "script-output", "map-export");

        // Lines of Factorio's log that say how far it has come, in percent of the whole run.
        (string Marker, string Stage, int Percent)[] stages =
        [
            ("Loading mod", "Starting Factorio", 5),
            ("Loading map", "Loading the save in Factorio", 15),
            ("Loading level.dat", "Loading the map", 20),
            ($"__{ExportMod}__/control.lua", "Reading the map from the game", 35),
            ("Applying migration", "Reading the map from the game", 85),
            ("Running update", "Finishing", 95),
        ];
        int reached = -1;
        Run(game, binary, workDirectory, ["--benchmark", Path.GetFullPath(savePath), "--benchmark-ticks", "1", "--benchmark-runs", "1"], line =>
        {
            for (int i = reached + 1; i < stages.Length; i++)
            {
                if (!line.Contains(stages[i].Marker, StringComparison.Ordinal))
                    continue;
                reached = i;
                progress?.Invoke(stages[i].Stage, stages[i].Percent);
                break;
            }
        }, log, timeout ?? TimeSpan.FromMinutes(30));

        string error = Path.Combine(output, "error.txt");
        if (File.Exists(error))
            throw new FactorioRunException($"The export in the game failed: {File.ReadAllText(error).Trim()}");
        if (!File.Exists(Path.Combine(output, "done")))
            throw new FactorioRunException("Factorio ended without exporting the map; see the lines above.");
        return output;
    }

    /// <summary>Writes every prototype of the game with these mods as JSON (data-raw-dump.json): icons, chart colours; returns its path.</summary>
    public static string DumpData(FactorioInstallation game, string binary, ModSet mods, string workDirectory, Action<string> log)
    {
        Prepare(game, workDirectory, mods, withExporter: false);
        Run(game, binary, workDirectory, ["--dump-data"], _ => { }, log, TimeSpan.FromMinutes(10));
        string dump = Path.Combine(workDirectory, "script-output", "data-raw-dump.json");
        return File.Exists(dump) ? dump : throw new FactorioRunException("Factorio did not write data-raw-dump.json.");
    }

    /// <summary>
    /// A write-data folder of its own, so that the player's own config, mods and saves are never touched: a
    /// config that points at the game's data, and a mod folder with exactly the mods to load.
    /// </summary>
    private static void Prepare(FactorioInstallation game, string workDirectory, ModSet modSet, bool withExporter)
    {
        if (Directory.Exists(workDirectory))
        {
            Directory.Delete(workDirectory, recursive: true);
        }
        string mods = Path.Combine(workDirectory, "mods");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(Path.Combine(workDirectory, "config"));
        File.WriteAllText(Path.Combine(workDirectory, "config", "config.ini"),
            $"[path]\nread-data={game.DataDirectory}\nwrite-data={Path.GetFullPath(workDirectory)}\n\n[other]\ncheck-updates=false\nenable-crash-log-uploading=false\n");

        foreach (var mod in modSet.Mods)
        {
            string link = Path.Combine(mods, Path.GetFileName(mod.Path));
            if (Directory.Exists(mod.Path))
            {
                Directory.CreateSymbolicLink(link, Path.GetFullPath(mod.Path));
            }
            else
            {
                File.CreateSymbolicLink(link, Path.GetFullPath(mod.Path));
            }
        }
        // Built-in mods (space-age, quality, …) are on exactly when the save or one of its mods needs them.
        var list = game.BuiltInMods.Keys.Union(modSet.BuiltIn).Select(name => new { name, enabled = modSet.BuiltIn.Contains(name) })
            .Concat(modSet.Mods.Select(mod => new { name = mod.Info.Name, enabled = true })).ToList();
        if (withExporter)
        {
            list.Add(new { name = ExportMod, enabled = true });
            WriteExporter(Path.Combine(mods, ExportMod), game.Version);
        }
        File.WriteAllText(Path.Combine(mods, "mod-list.json"), JsonSerializer.Serialize(new { mods = list }));
        if (modSet.StartupSettings is { } settings)
        {
            WriteSettings(Path.Combine(mods, "mod-settings.dat"), game.Version, settings);
        }
    }

    /// <summary>
    /// Writes the save's startup settings as the game's mod-settings.dat: the mods' prototypes depend on them (which
    /// buildings there are, how large they are). The file is the game's version, a zero byte and a property tree with
    /// the one entry "startup".
    /// </summary>
    private static void WriteSettings(string path, Version version, byte[] startup)
    {
        using var writer = new BinaryWriter(File.Create(path));
        foreach (int part in new[] { version.Major, version.Minor, Math.Max(version.Build, 0), 0 })
        {
            writer.Write((ushort)part);
        }
        writer.Write((byte)0);
        writer.Write((byte)PropertyTree.Dictionary);
        writer.Write((byte)0);
        writer.Write(1u);
        writer.Write((byte)0);
        writer.Write((byte)"startup".Length);
        writer.Write("startup"u8);
        writer.Write(startup);
    }

    private static void WriteExporter(string directory, Version gameVersion)
    {
        Directory.CreateDirectory(directory);
        var assembly = Assembly.GetExecutingAssembly();
        foreach (string file in new[] { "info.json", "control.lua" })
        {
            using var stream = assembly.GetManifestResourceStream($"Assets/exporter/{file}")
                ?? throw new InvalidOperationException($"Missing embedded exporter file {file}.");
            using var reader = new StreamReader(stream);
            string text = reader.ReadToEnd();
            // A mod is only loaded by the game version it says it is for.
            if (file == "info.json")
                text = text.Replace("\"factorio_version\": \"2.0\"", $"\"factorio_version\": \"{gameVersion.Major}.{gameVersion.Minor}\"");
            File.WriteAllText(Path.Combine(directory, file), text);
        }
    }

    private static void Run(FactorioInstallation game, string binary, string workDirectory, string[] arguments, Action<string> onLine,
        Action<string> log, TimeSpan timeout)
    {
        var start = new ProcessStartInfo(binary)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            WorkingDirectory = workDirectory,
        };
        foreach (string arg in new[] { "--config", Path.Combine(workDirectory, "config", "config.ini"), "--mod-directory", Path.Combine(workDirectory, "mods") }
                     // the headless server has no sound, and no option to switch it off
                     .Concat(game.HasGraphics ? ["--disable-audio"] : []).Concat(arguments))
            start.ArgumentList.Add(arg);

        // The game's error lines say most when it fails; after an unknown option it prints that first and then its
        // usage text, so errors are kept apart from the last lines.
        var tail = new Queue<string>();
        var errors = new List<string>();
        void Line(string? line)
        {
            if (line is null)
                return;
            lock (tail)
            {
                tail.Enqueue(line);
                if (tail.Count > 30)
                    tail.Dequeue();
                if ((line.Contains("Error", StringComparison.Ordinal) || line.Contains("does not exist", StringComparison.Ordinal)) && errors.Count < 20)
                    errors.Add(line.Trim());
            }
            onLine(line);
            // Factorio's own log is long; errors and the export's progress are what matter here.
            if (line.Contains("Error", StringComparison.Ordinal) || line.Contains("Loading map", StringComparison.Ordinal))
                log("  factorio: " + line.Trim());
        }

        log($"  Running Factorio {game.VersionText} from {game.Directory}");
        using var process = Process.Start(start) ?? throw new FactorioRunException("Factorio could not be started.");
        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new FactorioRunException($"Factorio did not finish within {timeout.TotalMinutes:0} minutes.") { TimedOut = true };
        }
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            string last;
            lock (tail)
                last = string.Join("\n", errors.Count > 0 ? errors.TakeLast(8) : tail.Where(l => l.Trim().Length > 0).TakeLast(8));
            throw new FactorioRunException($"Factorio ended with exit code {process.ExitCode}:\n{last}");
        }
    }
}

/// <summary>Running the game failed; the message tells why.</summary>
public sealed class FactorioRunException(string message) : Exception(message)
{
    /// <summary>The game was stopped because it took too long: trying again would take as long.</summary>
    public bool TimedOut { get; init; }
}
