using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FactorioMapRenderer.Game;

/// <summary>
/// Downloads mods a save needs from Factorio's mod portal, as the game does when it syncs its mods with a save. The
/// portal only hands out files to a Factorio account: its user name and token (both in the game's player-data.json).
/// </summary>
/// <param name="site">Another address than the mod portal's, for tests.</param>
public sealed partial class ModPortal(string userName, string token, string targetDirectory, Action<string> log, string site = ModPortal.Site)
{
    public const string Site = "https://mods.factorio.com";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    private sealed record Release(string Version, string FactorioVersion, string DownloadUrl, string Sha1);

    /// <summary>
    /// Fetches a mod for this Factorio version into the mods folder: the wanted version where it runs in this game,
    /// else the newest one that does. Returns the file, or null (with the reason in the log) when there is none: a mod
    /// that cannot be had must not stop the map.
    /// </summary>
    public async Task<string?> FetchAsync(string name, string? wantedVersion, Version gameVersion, CancellationToken cancel = default)
    {
        try
        {
            if (await ChooseAsync(name, wantedVersion, gameVersion, cancel) is not { } release)
            {
                log($"  The mod portal has no {name} for Factorio {gameVersion.ToString(2)}.");
                return null;
            }
            string file = Path.Combine(targetDirectory, $"{name}_{release.Version}.zip");
            if (File.Exists(file) && await Sha1Async(file, cancel) == release.Sha1)
            {
                return file;
            }
            log($"  Downloading {name} {release.Version} from the mod portal");
            await DownloadAsync(name, release, file, cancel);
            return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException or IOException
                                       or UnauthorizedAccessException or TaskCanceledException && !cancel.IsCancellationRequested)
        {
            log($"  {name} could not be downloaded: {ex.Message}");
            return null;
        }
    }

    /// <summary>Asks the portal for a mod's releases and picks one this game loads; null when there is none.</summary>
    private async Task<Release?> ChooseAsync(string name, string? wantedVersion, Version gameVersion, CancellationToken cancel)
    {
        // names come out of a save or a mod, and become part of an address and a file name here
        if (!PortalName().IsMatch(name))
        {
            return null;
        }
        using var response = await Http.GetAsync($"{site}/api/mods/{Uri.EscapeDataString(name)}", cancel);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
        var releases = doc.RootElement.GetProperty("releases").EnumerateArray()
            .Select(r => new Release(r.GetProperty("version").GetString()!, r.GetProperty("info_json").GetProperty("factorio_version").GetString()!,
                r.GetProperty("download_url").GetString()!, r.GetProperty("sha1").GetString()!))
            .Where(r => r.FactorioVersion == gameVersion.ToString(2) && Version.TryParse(r.Version, out _))
            .OrderByDescending(r => Version.Parse(r.Version)).ToList();
        return releases.FirstOrDefault(r => r.Version == wantedVersion) ?? releases.FirstOrDefault();
    }

    /// <summary>
    /// Saves the release next to its final name first and checks it against the portal's SHA-1, so that the mods
    /// folder never holds half a mod, or the login page the portal answers a wrong token with.
    /// </summary>
    private async Task DownloadAsync(string name, Release release, string file, CancellationToken cancel)
    {
        Directory.CreateDirectory(targetDirectory);
        string partial = file + ".partial";
        try
        {
            string url = $"{site}{release.DownloadUrl}?username={Uri.EscapeDataString(userName)}&token={Uri.EscapeDataString(token)}";
            using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                bool login = response.Content.Headers.ContentType?.MediaType == "text/html";
                if (login || response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    throw new InvalidOperationException("the mod portal refused the login; check FMR_MOD_PORTAL_USER and FMR_MOD_PORTAL_TOKEN.");
                }
                response.EnsureSuccessStatusCode();
                await using var stream = File.Create(partial);
                await response.Content.CopyToAsync(stream, cancel);
            }
            if (await Sha1Async(partial, cancel) != release.Sha1)
            {
                throw new InvalidOperationException($"the download of {name} {release.Version} is damaged (wrong checksum).");
            }
            File.Move(partial, file, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    /// <summary>The checksum the portal lists its files with, in lower case.</summary>
    private static async Task<string> Sha1Async(string file, CancellationToken cancel)
    {
        await using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(await SHA1.HashDataAsync(stream, cancel));
    }

    [GeneratedRegex(@"^[A-Za-z0-9_\- ]{1,100}$")]
    private static partial Regex PortalName();
}
