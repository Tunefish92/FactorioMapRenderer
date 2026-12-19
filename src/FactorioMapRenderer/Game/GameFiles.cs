using System.IO.Compression;
using SkiaSharp;

namespace FactorioMapRenderer.Game;

/// <summary>
/// The files prototypes name, like "__base__/graphics/icons/x.png": those of the game's own mods lie in its data
/// folder, those of mods from the portal in their zips (read in place, nothing is unpacked) or folders.
/// </summary>
internal sealed class GameFiles : IDisposable
{
    private readonly string _dataDirectory;
    private readonly Dictionary<string, string> _folders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ZipArchive Zip, string Root)> _zips = new(StringComparer.Ordinal);

    /// <summary>Opens the zips of these mods; they stay open until this is disposed.</summary>
    public GameFiles(string dataDirectory, IEnumerable<ModFile> mods)
    {
        _dataDirectory = dataDirectory;
        foreach (var mod in mods)
        {
            if (Directory.Exists(mod.Path))
            {
                _folders[mod.Info.Name] = mod.Path;
                continue;
            }
            var zip = ZipFile.OpenRead(mod.Path);
            string info = ModSet.InfoEntry(zip)?.FullName ?? "info.json";
            _zips[mod.Info.Name] = (zip, info[..^"info.json".Length]);
        }
    }

    /// <summary>Decodes a picture; null when it is not there (the headless server has no graphics) or is none.</summary>
    public SKBitmap? Decode(string path)
    {
        using var stream = Open(path);
        return stream is null ? null : SKBitmap.Decode(stream);
    }

    /// <summary>The English texts of the mods from the portal, file by file; the game's own are read from its data folder.</summary>
    public IEnumerable<IReadOnlyList<string>> ModLocales()
    {
        foreach (string folder in _folders.Values)
        {
            string locale = Path.Combine(folder, "locale", "en");
            if (!Directory.Exists(locale))
            {
                continue;
            }
            foreach (string file in Directory.EnumerateFiles(locale, "*.cfg", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                yield return File.ReadAllLines(file);
            }
        }
        foreach (var (zip, root) in _zips.Values)
        {
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(root + "locale/en/", StringComparison.Ordinal) && e.Name.EndsWith(".cfg", StringComparison.Ordinal)))
            {
                using var reader = new StreamReader(entry.Open());
                yield return reader.ReadToEnd().Split('\n');
            }
        }
    }

    /// <summary>
    /// The file's content in memory (pictures are decoded by seeking in it); null when there is no such file. A path
    /// that climbs out of its mod is refused: it comes from a mod, which has no business elsewhere on this machine.
    /// </summary>
    private MemoryStream? Open(string path)
    {
        if (path.Split('/', '\\').Contains(".."))
        {
            return null;
        }
        // "__mod name__/path in the mod"; names can hold underscores themselves
        int end = path.StartsWith("__", StringComparison.Ordinal) ? path.IndexOf("__/", 2, StringComparison.Ordinal) : -1;
        string mod = end > 0 ? path[2..end] : "", rest = end > 0 ? path[(end + 3)..] : path;
        if (_zips.TryGetValue(mod, out var zipped))
        {
            if (zipped.Zip.GetEntry(zipped.Root + rest) is not { } entry)
            {
                return null;
            }
            var content = new MemoryStream();
            using (var stream = entry.Open())
            {
                stream.CopyTo(content);
            }
            content.Position = 0;
            return content;
        }
        string file = Path.Combine(_folders.TryGetValue(mod, out string? folder) ? folder : Path.Combine(_dataDirectory, mod), rest);
        return File.Exists(file) ? new MemoryStream(File.ReadAllBytes(file)) : null;
    }

    /// <summary>Closes the mods' zips.</summary>
    public void Dispose()
    {
        foreach (var (zip, _) in _zips.Values)
        {
            zip.Dispose();
        }
    }
}
