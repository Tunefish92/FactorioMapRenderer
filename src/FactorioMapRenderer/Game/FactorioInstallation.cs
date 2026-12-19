using System.Text.Json;

namespace FactorioMapRenderer.Game;

/// <summary>
/// A Factorio that can be run: the full game (Steam, standalone) or the headless server. Only Linux builds can
/// run here; the Windows and macOS game can still give its graphics and names (<see cref="GameData"/>).
/// </summary>
/// <param name="Directory">The folder with bin/ and data/.</param>
/// <param name="Binary">The Linux executable, or null when this installation cannot run here.</param>
public sealed record FactorioInstallation(string Directory, string DataDirectory, string? Binary, Version Version)
{
    /// <summary>The headless server has no graphics; icons then come from the bundled game data.</summary>
    public bool HasGraphics => System.IO.Directory.Exists(Path.Combine(DataDirectory, "base", "graphics", "icons"));

    public string VersionText => $"{Version.Major}.{Version.Minor}.{Version.Build}";

    /// <summary>The mods that come with the game (base, space-age, quality, …): folders in data/ with an info.json.</summary>
    public IReadOnlyDictionary<string, ModInfo> BuiltInMods => _builtIn ??= System.IO.Directory.EnumerateDirectories(DataDirectory)
        .Select(dir => ModInfo.TryRead(Path.Combine(dir, "info.json")))
        .OfType<ModInfo>()
        .Where(m => m.Name != "core")
        .ToDictionary(m => m.Name, StringComparer.Ordinal);

    private IReadOnlyDictionary<string, ModInfo>? _builtIn;

    /// <summary>Reads the installation in <paramref name="directory"/>, or returns null if there is none.</summary>
    public static FactorioInstallation? TryOpen(string directory)
    {
        directory = Path.GetFullPath(directory);
        // A Steam library folder or the folder above the game is also accepted.
        foreach (string candidate in new[] { directory, Path.Combine(directory, "factorio"), Path.Combine(directory, "Factorio") })
        {
            string data = Path.Combine(candidate, "data");
            if (ModInfo.TryRead(Path.Combine(data, "base", "info.json")) is not { } baseMod)
                continue;
            return new FactorioInstallation(candidate, data, FindBinary(candidate), System.Version.Parse(baseMod.Version));
        }
        return null;
    }

    private static string? FindBinary(string directory)
    {
        string arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
        // The Steam build keeps the real binary in x64_ and a launcher script in x64.
        string[] candidates = arch == "arm64"
            ? ["bin/arm64/factorio"]
            : ["bin/x64_/factorio", "bin/x64/factorio"];
        return candidates.Select(c => Path.Combine(directory, c)).FirstOrDefault(IsElf);
    }

    private static bool IsElf(string path)
    {
        if (!File.Exists(path))
            return false;
        Span<byte> magic = stackalloc byte[4];
        using var file = File.OpenRead(path);
        return file.Read(magic) == 4 && magic.SequenceEqual((ReadOnlySpan<byte>)[0x7F, (byte)'E', (byte)'L', (byte)'F']);
    }

    /// <summary>
    /// The binary to start. A game copied from another machine often lost its executable bit, and a mounted
    /// game is read-only: then the binary (with the Steam library next to it) is copied into the cache. It
    /// finds the game's data through the config the runner writes, not next to itself.
    /// </summary>
    public string PrepareBinary(string cacheDirectory)
    {
        if (Binary is null)
            throw new InvalidOperationException($"The Factorio in {Directory} has no Linux binary for this machine.");
        if (OperatingSystem.IsWindows())
            return Binary;
        if ((File.GetUnixFileMode(Binary) & UnixFileMode.UserExecute) != 0 && CanExecute(Binary))
            return Binary;

        string target = Path.Combine(cacheDirectory, "factorio-bin", $"{VersionText}-{new FileInfo(Binary).Length}");
        string copy = Path.Combine(target, "factorio");
        if (!File.Exists(copy) || new FileInfo(copy).Length != new FileInfo(Binary).Length)
        {
            System.IO.Directory.CreateDirectory(target);
            foreach (string file in System.IO.Directory.EnumerateFiles(Path.GetDirectoryName(Binary)!))
                if (Path.GetFileName(file) is "factorio" || file.EndsWith(".so", StringComparison.Ordinal))
                    File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
            File.SetUnixFileMode(copy, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                       UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        return copy;
    }

    /// <summary>The executable bit is not enough: a folder mounted with noexec cannot run anything either.</summary>
    private static bool CanExecute(string binary)
    {
        try
        {
            using var probe = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(binary, "--version")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            });
            if (probe is null)
                return false;
            probe.StandardOutput.ReadToEnd();
            probe.WaitForExit(30_000);
            return probe.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>The parts of a mod's info.json the renderer needs.</summary>
/// <param name="FactorioVersion">The major version the mod is made for ("2.1"); the game loads no other.</param>
public sealed record ModInfo(string Name, string Version, IReadOnlyList<string> Dependencies, string FactorioVersion = "0.12")
{
    // the game is as forgiving
    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Reads an info.json file; null when there is none or it is not a mod's.</summary>
    public static ModInfo? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? TryParse(File.ReadAllText(path)) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Reads the text of an info.json; null when it is not a mod's.</summary>
    public static ModInfo? TryParse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, Lenient);
            var root = doc.RootElement;
            var dependencies = root.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array
                ? deps.EnumerateArray().Select(d => d.GetString() ?? "").ToList()
                : [];
            // left out, the game takes 0.12
            string factorio = root.TryGetProperty("factorio_version", out var made) ? made.GetString() ?? "" : "0.12";
            return new ModInfo(root.GetProperty("name").GetString()!, root.GetProperty("version").GetString()!, dependencies, factorio);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>For comparing; 0.0.0 for a version that is none.</summary>
    public Version ParsedVersion => System.Version.TryParse(Version, out var version) ? Normalise(version) : new Version(0, 0, 0);

    /// <summary>Whether a game of this version loads the mod: only one made for the same major version ("2.1").</summary>
    public bool IsFor(Version game) => System.Version.TryParse(FactorioVersion, out var made) && made.Major == game.Major && made.Minor == game.Minor;

    /// <summary>The mods this one cannot be loaded without.</summary>
    public IEnumerable<ModRequirement> Requirements => Dependencies.Select(ModRequirement.TryParse).OfType<ModRequirement>();

    /// <summary>Three numbers, so that "2.1" and "2.1.0" are the same version.</summary>
    internal static Version Normalise(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));
}
