using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FactorioMapRenderer.Game;
using FactorioMapRenderer.Save;
using FactorioMapRenderer.Tests.TestSupport;
using SkiaSharp;

namespace FactorioMapRenderer.Tests;

/// <summary>Which mods a save is loaded with, where they come from, and what the map shows of them.</summary>
public sealed class ModTests : IDisposable
{
    private readonly string _root = TestFiles.TempDirectory();
    private string Mods => Path.Combine(_root, "mods");
    private FactorioInstallation Game => SyntheticMods.Game(Path.Combine(_root, "game"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void The_saves_own_version_of_a_mod_comes_before_a_newer_one()
    {
        SyntheticMods.Write(Mods, "Warehousing", "1.1.0");
        SyntheticMods.Write(Mods, "Warehousing", "1.2.0");
        var set = ModSet.Resolve(Game, SyntheticMods.Save(("Warehousing", "1.1.0"), ("quality", "2.1.28")), [Mods]);
        Assert.Equal("1.1.0", Assert.Single(set.Mods).Info.Version);
        Assert.Contains("quality", set.BuiltIn);
        Assert.Empty(set.Missing);
        // without that version, the newest there is
        Assert.Equal("1.2.0", Assert.Single(ModSet.Resolve(Game, SyntheticMods.Save(("Warehousing", "1.0.9")), [Mods]).Mods).Info.Version);
    }

    [Fact]
    public void A_mod_without_the_library_it_needs_is_left_out_with_all_that_need_it()
    {
        SyntheticMods.Write(Mods, "backpack", "0.1.2", dependencies: ["base >= 2.1", "library >= 0.0.1"]);
        SyntheticMods.Write(Mods, "backpack-extra", "1.0.0", dependencies: ["~ backpack"]);
        SyntheticMods.Write(Mods, "Warehousing", "1.1.0", dependencies: ["base >= 2.1.0", "? library", "+ nice-to-have", "! other"]);
        var save = SyntheticMods.Save(("backpack", "0.1.2"), ("backpack-extra", "1.0.0"), ("Warehousing", "1.1.0"), ("library", "0.0.3"));

        var set = ModSet.Resolve(Game, save, [Mods]);
        Assert.Equal("Warehousing", Assert.Single(set.Mods).Info.Name);
        Assert.Equal(["backpack", "backpack-extra", "library"], set.Missing.Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.Equal("it needs library >= 0.0.1", set.Missing.Single(m => m.Name == "backpack").Reason);

        // once the library is there, in any of the folders, all of them load
        SyntheticMods.Write(Path.Combine(_root, "server-mods"), "library", "0.0.3");
        Assert.Equal(4, ModSet.Resolve(Game, save, [Mods, Path.Combine(_root, "server-mods")]).Mods.Count);
    }

    [Fact]
    public void A_mod_for_another_Factorio_version_is_not_loaded()
    {
        SyntheticMods.Write(Mods, "Warehousing", "1.0.4", factorioVersion: "2.0");
        var set = ModSet.Resolve(Game, SyntheticMods.Save(("Warehousing", "1.0.4")), [Mods]);
        Assert.Empty(set.Mods);
        Assert.Equal("1.0.4 is for Factorio 2.0, not 2.1", Assert.Single(set.Missing).Reason);
    }

    [Theory]
    [InlineData("Krastorio 2 >= 1.3", "Krastorio 2", true)]
    [InlineData("~ library = 1.3.5", "library", true)]
    [InlineData("library < 1.3.5", "library", false)]
    [InlineData("library", "library", true)]
    [InlineData("? library", null, false)]
    [InlineData("(?) library >= 1.0", null, false)]
    [InlineData("+ quality >= 2.1.0", null, false)]
    [InlineData("! library", null, false)]
    public void Dependencies_are_read_as_the_game_does(string text, string? name, bool accepts)
    {
        var requirement = ModRequirement.TryParse(text);
        Assert.Equal(name, requirement?.Name);
        Assert.Equal(accepts, requirement?.Accepts("1.3.5") ?? false);
    }

    [Fact]
    public void Startup_settings_are_taken_from_the_save()
    {
        // {"big-chests": {"value": true}, "label": {"value": "a"}}, as the game writes it
        byte[] settings =
        [
            5, 0, 2, 0, 0, 0,
            0, 10, .. "big-chests"u8, 5, 0, 1, 0, 0, 0, 0, 5, .. "value"u8, 1, 0, 1,
            0, 5, .. "label"u8, 5, 0, 1, 0, 0, 0, 0, 5, .. "value"u8, 3, 0, 0, 1, (byte)'a',
        ];
        byte[] header = SyntheticExport.LevelHeader(2, 1, 28, "freeplay", ("base", 2, 1, 28))[..^64];
        Assert.Equal(settings, SaveHeader.Parse([.. header, 1, 2, 3, 4, .. settings, 9, 9, 9], "world").StartupSettings);
        // cut off, or none at all: the mods' defaults
        Assert.Null(SaveHeader.Parse([.. header, 1, 2, 3, 4, .. settings[..^3]], "world").StartupSettings);
        Assert.Null(SaveHeader.Parse([.. header, .. new byte[64]], "world").StartupSettings);
    }

    [Fact]
    public async Task Missing_mods_are_downloaded_from_the_mod_portal_and_checked()
    {
        byte[] file = File.ReadAllBytes(SyntheticMods.Write(Path.Combine(_root, "portal"), "Warehousing", "1.1.0"));
        string sha1 = Convert.ToHexStringLower(SHA1.HashData(file));
        object Release(string version, string factorio, string sum) =>
            new { version, download_url = $"/download/{version}", sha1 = sum, info_json = new { factorio_version = factorio } };
        byte[] listing = JsonSerializer.SerializeToUtf8Bytes(new { releases = new[] { Release("1.0.4", "2.0", "00"), Release("1.1.0", "2.1", sha1), Release("1.1.1", "2.1", "bad") } });
        var requests = new List<string>();
        using var portal = new FakePortal(url =>
        {
            requests.Add(url);
            return url switch
            {
                "/api/mods/Warehousing" => ("application/json", listing),
                "/download/1.1.0?username=me&token=se%26cret" or "/download/1.1.1?username=me&token=se%26cret" => ("application/zip", file),
                _ when url.StartsWith("/download/", StringComparison.Ordinal) => ("text/html", "<html>log in</html>"u8.ToArray()),
                _ => null,
            };
        });
        var log = new List<string>();
        ModPortal Login(string token) => new("me", token, Mods, log.Add, portal.Address);
        var game = new Version(2, 1, 28);

        string? path = await Login("se&cret").FetchAsync("Warehousing", "1.1.0", game, TestContext.Current.CancellationToken);
        Assert.Equal(Path.Combine(Mods, "Warehousing_1.1.0.zip"), path);
        Assert.Equal(file, File.ReadAllBytes(path!));
        // a second time nothing is downloaded again
        int before = requests.Count;
        Assert.Equal(path, await Login("se&cret").FetchAsync("Warehousing", "1.1.0", game, TestContext.Current.CancellationToken));
        Assert.Equal(before + 1, requests.Count);

        File.Delete(path!);
        Assert.Null(await Login("wrong").FetchAsync("Warehousing", "1.1.0", game, TestContext.Current.CancellationToken)); // the login page
        Assert.Contains(log, line => line.Contains("refused the login", StringComparison.Ordinal));
        Assert.Null(await Login("se&cret").FetchAsync("Warehousing", "1.1.1", game, TestContext.Current.CancellationToken)); // wrong checksum
        Assert.Null(await Login("se&cret").FetchAsync("unknown", null, game, TestContext.Current.CancellationToken));
        Assert.Null(await Login("se&cret").FetchAsync("../../etc", null, game, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Mods));
        Assert.DoesNotContain(log, line => line.Contains("cret", StringComparison.Ordinal));
    }

    [Fact]
    public void Names_icons_and_graphics_come_from_the_mods_files()
    {
        string zip = SyntheticMods.Write(Mods, "Warehousing", "1.1.0", files:
        [
            ("graphics/warehouse.png", Picture(128, 128)),
            ("locale/en/names.cfg", "[entity-name]\nwarehouse=Big warehouse\n"u8.ToArray()),
        ]);
        var dump = JsonNode.Parse("""
            {"container":{
              "warehouse":{"name":"warehouse","icon":"__Warehousing__/graphics/warehouse.png","icon_size":128,"collision_box":[[-1,-1],[1,1]],
                "picture":{"filename":"__Warehousing__/graphics/warehouse.png","width":128,"height":128,"scale":0.5}},
              "tinted-chest":{"name":"tinted-chest","icon":"__base__/graphics/icons/steel-chest.png","collision_box":[[-1,-1],[1,1]],
                "picture":{"layers":[{"filename":"__base__/graphics/chest.png","width":64,"height":64},
                                     {"filename":"__Warehousing__/graphics/warehouse.png","width":128,"height":128}]}},
              "climber":{"name":"climber","icon":"__Warehousing__/../../secret.png","collision_box":[[-1,-1],[1,1]]},
              "steel-chest":{"name":"steel-chest","icon":"__base__/graphics/icons/steel-chest.png","collision_box":[[-1,-1],[1,1]]}}}
            """)!.AsObject();
        // the bundled game data knows the steel chest
        string bundled = Path.Combine(_root, "gamedata");
        Directory.CreateDirectory(Path.Combine(bundled, "icons", "item"));
        File.WriteAllBytes(Path.Combine(bundled, "icons", "item", "steel-chest.png"), Picture(64, 64));
        File.WriteAllText(Path.Combine(bundled, GameData.DataFileName), """
            {"format":3,"gameVersion":"2.1.23","chart":{},"names":{"entity/steel-chest":"Steel chest"},"icons":["item/steel-chest"],"entityIcons":{}}
            """);
        File.WriteAllBytes(Path.Combine(_root, "secret.png"), Picture(64, 64));
        var known = GameData.Load(bundled, _ => { })!;
        string target = Path.Combine(_root, "mod-data");
        using (var files = new GameFiles(Game.DataDirectory, [ModSet.Open(zip)!]))
        {
            GameData.Write(dump, files, Game, target, new ModFilter(known, ["Warehousing"]), _ => { });
        }
        var data = known.With(GameData.Load(target, _ => { })!);

        Assert.Equal("Big warehouse", data.Name("entity", "warehouse"));
        Assert.True(File.Exists(data.IconFile(data.IconKey("entity", "warehouse")!)));
        Assert.Equal(new SpriteBox(-1, -1, 2, 2), data.Sprite("warehouse", "0")!.Value.Box);
        Assert.True(File.Exists(data.SpriteFile(data.Sprite("warehouse", "0")!.Value.Key)));
        // half of its picture is the game's, which the headless server has not: no half picture, but the bundled icon
        Assert.Null(data.Sprite("tinted-chest", "0"));
        Assert.NotNull(data.IconKey("entity", "tinted-chest"));
        Assert.Null(data.IconKey("entity", "climber"));
        // the game's own stays
        Assert.Equal("Steel chest", data.Name("entity", "steel-chest"));
        Assert.False(File.Exists(Path.Combine(target, "icons", "entity", "steel-chest.png")));
    }

    /// <summary>A red picture as a PNG file.</summary>
    private static byte[] Picture(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Red);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Answers on a free local port in the mod portal's place; null is "not found".</summary>
    private sealed class FakePortal : IDisposable
    {
        private readonly HttpListener _listener = new();
        public string Address { get; }

        public FakePortal(Func<string, (string Type, byte[] Body)?> answer)
        {
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Address = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
            }
            _listener.Prefixes.Add(Address + "/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    var context = await _listener.GetContextAsync();
                    if (answer(context.Request.RawUrl!) is var (type, body))
                    {
                        context.Response.ContentType = type;
                        context.Response.OutputStream.Write(body);
                    }
                    else
                    {
                        context.Response.StatusCode = 404;
                    }
                    context.Response.Close();
                }
            });
        }

        public void Dispose() => _listener.Close();
    }
}
