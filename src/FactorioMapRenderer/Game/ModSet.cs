using System.IO.Compression;
using System.Text.RegularExpressions;
using FactorioMapRenderer.Save;

namespace FactorioMapRenderer.Game;

/// <summary>A mod from the mod portal on this machine: what its info.json says and where its zip or folder is.</summary>
public sealed record ModFile(ModInfo Info, string Path);

/// <summary>A mod the save was played with that cannot be loaded, and why; the log and the map's details name it.</summary>
public sealed record MissingMod(string Name, string Version, string Reason);

/// <summary>
/// The mods one run of the game loads: the game's own ones that are switched on, and the files of those from the mod
/// portal. Every mod in it has all the mods it needs, because Factorio refuses to start at all when one has not.
/// </summary>
public sealed record ModSet(IReadOnlySet<string> BuiltIn, IReadOnlyList<ModFile> Mods, IReadOnlyList<MissingMod> Missing)
{
    /// <summary>The save's startup settings (see <see cref="SaveHeader.StartupSettings"/>), or null for the mods' defaults.</summary>
    public byte[]? StartupSettings { get; init; }

    /// <summary>Everything that comes with the game and nothing else: for exporting the game's own data.</summary>
    public static ModSet BuiltInOnly(FactorioInstallation game) =>
        new(game.BuiltInMods.Keys.Append("base").ToHashSet(StringComparer.Ordinal), [], []);

    /// <summary>The same run without the mods from the portal, for when the game does not start with them.</summary>
    public ModSet WithoutPortalMods(string reason) => this with
    {
        Mods = [],
        Missing = [.. Missing, .. Mods.Select(m => new MissingMod(m.Info.Name, m.Info.Version, reason))],
    };

    /// <summary>
    /// Finds the mods of a save, in the save's own version where that is at hand, with the mods they need in turn.
    /// Mods the game would not start with (made for another Factorio version, or lacking a mod they need) are left
    /// out and listed as missing, so that the map is drawn without them instead of not at all.
    /// </summary>
    /// <param name="directories">Folders with mods, as zip files or unpacked.</param>
    /// <param name="download">Fetches a mod that is in none of them (name, wanted version) and returns its file; null without a mod portal login.</param>
    public static ModSet Resolve(FactorioInstallation game, SaveHeader header, IReadOnlyList<string> directories,
        Func<string, string?, string?>? download = null)
    {
        var wantedVersions = header.Mods.ToDictionary(m => m.Name, m => m.Version, StringComparer.Ordinal);
        var builtIn = new HashSet<string>(StringComparer.Ordinal) { "base" };
        var found = new Dictionary<string, ModFile>(StringComparer.Ordinal);
        var missing = new Dictionary<string, MissingMod>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(header.Mods.Select(m => m.Name));
        while (queue.TryDequeue(out string? name))
        {
            if (!seen.Add(name))
            {
                continue;
            }
            if (game.BuiltInMods.TryGetValue(name, out var info))
            {
                builtIn.Add(name);
            }
            else if (name != "base")
            {
                string? version = wantedVersions.GetValueOrDefault(name);
                var file = Find(name, version, game.Version, directories, download, out string reason);
                if (file is null)
                {
                    missing[name] = new MissingMod(name, version ?? "", reason);
                    continue;
                }
                found[name] = file;
                info = file.Info;
            }
            foreach (var dependency in info?.Requirements ?? [])
            {
                queue.Enqueue(dependency.Name);
            }
        }
        DropUnsatisfied(game, builtIn, found, missing);
        return new ModSet(builtIn, found.Values.ToList(), missing.Values.ToList()) { StartupSettings = header.StartupSettings };
    }

    /// <summary>Takes out mods whose needs are not met, until none is left: taking one out can break another.</summary>
    private static void DropUnsatisfied(FactorioInstallation game, HashSet<string> builtIn, Dictionary<string, ModFile> found,
        Dictionary<string, MissingMod> missing)
    {
        string? VersionOf(string name) => found.TryGetValue(name, out var file) ? file.Info.Version
            : name == "base" ? game.VersionText
            : builtIn.Contains(name) ? game.BuiltInMods[name].Version
            : null;

        bool dropped = true;
        while (dropped)
        {
            dropped = false;
            foreach (var mod in found.Values.ToList())
            {
                if (mod.Info.Requirements.FirstOrDefault(d => !d.Accepts(VersionOf(d.Name))) is not { } unmet)
                {
                    continue;
                }
                found.Remove(mod.Info.Name);
                missing[mod.Info.Name] = new MissingMod(mod.Info.Name, mod.Info.Version, $"it needs {unmet}");
                dropped = true;
            }
        }
    }

    /// <summary>
    /// The file of one mod: the save's version from the folders, else from the mod portal, else the newest one in the
    /// folders. Only files made for this Factorio count, the game does not start with any other.
    /// </summary>
    private static ModFile? Find(string name, string? version, Version gameVersion, IReadOnlyList<string> directories,
        Func<string, string?, string?>? download, out string reason)
    {
        var local = directories.SelectMany(d => Candidates(d, name)).Select(Open).OfType<ModFile>().Where(m => m.Info.Name == name).ToList();
        var loadable = local.Where(m => m.Info.IsFor(gameVersion)).OrderByDescending(m => m.Info.ParsedVersion).ToList();
        reason = "";
        if (loadable.FirstOrDefault(m => m.Info.Version == version) is { } exact)
        {
            return exact;
        }
        if (download?.Invoke(name, version) is { } path && Open(path) is { } fetched && fetched.Info.Name == name && fetched.Info.IsFor(gameVersion))
        {
            return fetched;
        }
        reason = local.Count > 0 && loadable.Count == 0
            ? $"{string.Join(", ", local.Select(m => m.Info.Version))} is for Factorio {local[0].Info.FactorioVersion}, not {gameVersion.ToString(2)}"
            : "not in the mods folder";
        return loadable.FirstOrDefault();
    }

    /// <summary>The entries of a mods folder that can be this mod: "name_1.2.3.zip", "name_1.2.3" or "name".</summary>
    private static IEnumerable<string> Candidates(string directory, string name)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }
        return Directory.EnumerateFileSystemEntries(directory).Where(path =>
        {
            string file = Path.GetFileName(path);
            if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                file = file[..^4];
            }
            return file == name || file.StartsWith(name + "_", StringComparison.Ordinal) && System.Version.TryParse(file[(name.Length + 1)..], out _);
        });
    }

    /// <summary>Reads a mod's info.json from its zip or folder; null for anything that is not a readable mod.</summary>
    internal static ModFile? Open(string path)
    {
        if (Directory.Exists(path))
        {
            return ModInfo.TryRead(Path.Combine(path, "info.json")) is { } info ? new ModFile(info, path) : null;
        }
        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (InfoEntry(zip) is not { } entry)
            {
                return null;
            }
            using var reader = new StreamReader(entry.Open());
            return ModInfo.TryParse(reader.ReadToEnd()) is { } info ? new ModFile(info, path) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The info.json of a zipped mod: it lies in the one folder of the zip, whatever that is called.</summary>
    internal static ZipArchiveEntry? InfoEntry(ZipArchive zip) =>
        zip.Entries.FirstOrDefault(e => e.Name == "info.json" && e.FullName.Count(c => c == '/') <= 1);
}

/// <summary>A mod another one cannot be loaded without, with the version it has to have ("DuHLibs >= 0.0.1").</summary>
public sealed partial record ModRequirement(string Name, string Operator, Version? Version)
{
    /// <summary>
    /// Reads an entry of "dependencies". Null for what need not be there: "? x" and "(?) x" are optional, "+ x" only
    /// recommended, "! x" excludes x. "~ x" is required like "x", it just does not change the load order.
    /// </summary>
    public static ModRequirement? TryParse(string text)
    {
        var match = Pattern().Match(text);
        if (!match.Success || match.Groups["prefix"].Value is not ("" or "~"))
        {
            return null;
        }
        var version = System.Version.TryParse(match.Groups["version"].Value, out var parsed) ? ModInfo.Normalise(parsed) : null;
        return new ModRequirement(match.Groups["name"].Value, version is null ? "" : match.Groups["operator"].Value, version);
    }

    /// <summary>Whether this version of the mod will do; null stands for a mod that is not there.</summary>
    public bool Accepts(string? version)
    {
        if (version is null)
        {
            return false;
        }
        if (Version is null || !System.Version.TryParse(version, out var parsed))
        {
            return true;
        }
        int order = ModInfo.Normalise(parsed).CompareTo(Version);
        return Operator switch
        {
            ">=" => order >= 0,
            ">" => order > 0,
            "<=" => order <= 0,
            "<" => order < 0,
            _ => order == 0,
        };
    }

    /// <summary>As the mod's info.json writes it, for messages.</summary>
    public override string ToString() => Version is null ? Name : $"{Name} {Operator} {Version}";

    [GeneratedRegex(@"^\s*(?<prefix>!|\?|\(\?\)|~|\+)?\s*(?<name>[^<>=]+?)\s*((?<operator><=|>=|<|>|=)\s*(?<version>\d+(\.\d+)+)\s*)?$")]
    private static partial Regex Pattern();
}
