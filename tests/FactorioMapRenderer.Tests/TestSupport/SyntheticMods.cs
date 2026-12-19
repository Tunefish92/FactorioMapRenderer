using System.IO.Compression;
using System.Text.Json;
using FactorioMapRenderer.Game;
using FactorioMapRenderer.Save;

namespace FactorioMapRenderer.Tests.TestSupport;

/// <summary>Mods as the mod portal has them, and a game folder with just enough in it to look for mods.</summary>
internal static class SyntheticMods
{
    /// <summary>Writes "name_version.zip" with an info.json and these further files; returns its path.</summary>
    public static string Write(string directory, string name, string version, string factorioVersion = "2.1", string[]? dependencies = null,
        params (string Path, byte[] Content)[] files)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"{name}_{version}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        // the folder in the zip need not have the version in its name
        Add(zip, $"{name}/info.json", JsonSerializer.SerializeToUtf8Bytes(new
        {
            name,
            version,
            title = name,
            author = "test",
            factorio_version = factorioVersion,
            dependencies = dependencies ?? ["base"],
        }));
        foreach (var (file, content) in files)
        {
            Add(zip, $"{name}/{file}", content);
        }
        return path;
    }

    /// <summary>A folder that passes for a Factorio 2.1.28 with Quality, without a binary.</summary>
    public static FactorioInstallation Game(string directory)
    {
        foreach (string mod in new[] { "base", "quality" })
        {
            string folder = Path.Combine(directory, "data", mod);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "info.json"), $$"""{"name":"{{mod}}","version":"2.1.28","factorio_version":"2.1","dependencies":[]}""");
        }
        return FactorioInstallation.TryOpen(directory)!;
    }

    /// <summary>A save played with these mods.</summary>
    public static SaveHeader Save(params (string Name, string Version)[] mods) =>
        new("world", new Version(2, 1, 28, 0), "freeplay", [new SaveMod("base", "2.1.28"), .. mods.Select(m => new SaveMod(m.Name, m.Version))]);

    private static void Add(ZipArchive zip, string path, byte[] content)
    {
        using var stream = zip.CreateEntry(path).Open();
        stream.Write(content);
    }
}
