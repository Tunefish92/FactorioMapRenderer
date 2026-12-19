using System.Text.Json;
using FactorioMapRenderer.Game;
using FactorioMapRenderer.Rendering;
using FactorioMapRenderer.Tests.TestSupport;
using FactorioMapRenderer.World;

namespace FactorioMapRenderer.Tests;

public sealed class MapExportTests
{
    [Fact]
    public void Run_length_coded_chunks_decode_to_1024_tiles()
    {
        var codes = new Dictionary<int, int> { [0] = 0, [7] = 1 };
        var tiles = MapExport.DecodeChunk("7*3,0,7*1020", codes);
        Assert.Equal(1024, tiles.Length);
        Assert.Equal([1, 1, 1, 0, 1], tiles[..5].Select(t => (int)t));
        Assert.Equal(1, tiles[^1]);
    }

    [Fact]
    public void Reads_meta_and_surface()
    {
        string dir = SyntheticExport.Write(TestFiles.TempDirectory());
        try
        {
            var export = MapExport.Read(dir, SyntheticExport.Header, "test.zip", null);
            var surface = Assert.Single(export.Surfaces);
            Assert.Equal("nauvis", surface.Planet);
            Assert.Equal(4, surface.Chunks.Count);
            Assert.Equal(24, surface.Resources.Count);
            Assert.Single(surface.Wires);
            Assert.Equal("Home", Assert.Single(surface.Tags).Text);
            Assert.Equal(12, surface.Counted["small-biter"]);
            Assert.Equal(1200, surface.ItemsProduced["iron-plate"]);
            Assert.Equal("Engineer", Assert.Single(export.Players).Name);
            Assert.Equal(2, export.PlayerForce!.RocketsLaunched);
            // the export mod itself is not one of the save's mods
            Assert.DoesNotContain(FactorioRunner.ExportMod, export.Mods.Keys);
            // water in the first rows of the top left chunk
            Assert.Equal("water", surface.Tiles[surface.Chunks[(-1, -1)][0]].Name);
            Assert.Equal("grass-1", surface.Tiles[surface.Chunks[(-1, -1)][1023]].Name);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Clusters_points_that_lie_close_together()
    {
        var points = new List<(float X, float Y)> { (0, 0), (1, 0), (2, 1), (50, 50), (51, 50), (200, 0) };
        var clusters = SurfaceMap.Cluster(points, p => p, 3);
        Assert.Equal([3, 2, 1], clusters.Select(c => c.Count).OrderDescending());
    }

    [Fact]
    public void Ticks_and_amounts_read_well()
    {
        Assert.Equal("1 h 00 min", SurfaceMap.Duration(216000));
        Assert.Equal("2 d 1 h", SurfaceMap.Duration(60L * 3600 * 49));
        Assert.Equal("1.5M", SurfaceMap.Amount(1_500_000));
        Assert.Equal("950", SurfaceMap.Amount(950));
    }
}

public sealed class MapPipelineTests
{
    [Fact]
    public void Export_becomes_layers_markers_tiles_and_a_page()
    {
        string root = TestFiles.TempDirectory();
        try
        {
            string exportDir = SyntheticExport.Write(Path.Combine(root, "export"));
            string output = Path.Combine(root, "map");
            var export = MapExport.Read(exportDir, SyntheticExport.Header, "test.zip", DateTime.UtcNow);
            var game = GameData.Empty;
            var surface = SurfaceMap.Build(export.Surfaces[0], export, game)!;

            Assert.Equal("Nauvis", surface.Title);
            Assert.Equal((-32, -32, 32, 32), surface.Bounds);
            Assert.Single(surface.Raster[Layers.Buildings]);
            Assert.Equal(8, surface.Raster[Layers.Belts].Count);
            Assert.Equal(3, surface.Raster[Layers.Power].Count); // two poles and their wire
            Assert.Single(surface.Raster[Layers.Enemies]);
            Assert.Single(surface.Markers[Layers.Patches].Markers);
            Assert.Equal("36k", surface.Markers[Layers.Patches].Markers[0].Details[1][1]);
            Assert.Single(surface.Markers[Layers.Nests].Markers);
            Assert.Equal("Iron [item=iron-plate] pickup", Assert.Single(surface.Markers[Layers.Stations].Markers).Name);
            Assert.Single(surface.Markers[Layers.Players].Markers);
            var machine = Assert.Single(surface.Inspect);
            Assert.Contains(machine.Details, row => row[0] == "Recipe" && row[1] == "Iron gear wheel");
            Assert.Equal(["Water", "Iron plate", "Iron gear wheel"], surface.Production.Select(p => p.Name));

            Directory.CreateDirectory(output);
            var tiles = TileRenderer.Render(surface, Path.Combine(output, "tiles", "1"), 7, game, _ => { });
            HtmlExporter.Export(export, [surface], new Dictionary<int, Dictionary<string, TileSet>> { [1] = tiles }, output, 7, game);

            // the ground is drawn at one pixel per tile, the factory at the highest zoom
            Assert.Equal(5, tiles["terrain"].MaxNativeZoom);
            Assert.Equal(7, tiles["buildings"].MaxNativeZoom);
            foreach (var (layer, set) in tiles)
                foreach (string tile in set.Tiles)
                    Assert.True(File.Exists(Path.Combine(output, "tiles", "1", layer, tile + ".png")), $"{layer}/{tile}");
            Assert.True(File.Exists(Path.Combine(output, "index.html")));
            Assert.True(File.Exists(Path.Combine(output, "viewer.js")));
            Assert.True(File.Exists(Path.Combine(output, "leaflet", "leaflet.js")));
            Assert.False(Directory.Exists(Path.Combine(output, "exporter")), "the export mod is not part of the page");

            string data = File.ReadAllText(Path.Combine(output, "map-data.js"));
            using var doc = JsonDocument.Parse(data[data.IndexOf('{')..(data.LastIndexOf('}') + 1)]);
            var s = Assert.Single(doc.RootElement.GetProperty("surfaces").EnumerateArray());
            Assert.Equal("nauvis", s.GetProperty("name").GetString());
            Assert.Contains(doc.RootElement.GetProperty("summary").EnumerateArray(), row => row[0].GetString() == "Rockets launched");
            Assert.Matches("^[0-9a-f]{12}$", doc.RootElement.GetProperty("build").GetString());
            Assert.StartsWith("(window.MAP_SURFACES = window.MAP_SURFACES || {})[1] = ", File.ReadAllText(Path.Combine(output, "surfaces", "1.js")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Close_up_the_game_graphics_are_layers_of_their_own()
    {
        string root = TestFiles.TempDirectory();
        try
        {
            // game data with one sprite (the assembling machine, 3 × 3 tiles) and one ground texture (grass, 2 variants)
            string data = Path.Combine(root, "gamedata");
            Directory.CreateDirectory(Path.Combine(data, "sprites", "assembling-machine-1"));
            Directory.CreateDirectory(Path.Combine(data, "tiles"));
            using (var machine = new SkiaSharp.SKBitmap(192, 192))
            {
                machine.Erase(SkiaSharp.SKColors.OrangeRed);
                using var file = File.Create(Path.Combine(data, "sprites", "assembling-machine-1", "0.png"));
                machine.Encode(file, SkiaSharp.SKEncodedImageFormat.Png, 100);
            }
            using (var grass = new SkiaSharp.SKBitmap(128, 64))
            {
                grass.Erase(SkiaSharp.SKColors.ForestGreen);
                using var file = File.Create(Path.Combine(data, "tiles", "grass-1.jpg"));
                grass.Encode(file, SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            }
            File.WriteAllText(Path.Combine(data, "gamedata.json"), """
                {"format":3,"gameVersion":"2.1.23","chart":{},"names":{},"icons":[],"entityIcons":{},
                 "sprites":{"assembling-machine-1":{"0":[-1.5,-1.5,3,3]}},"tiles":{"grass-1":[0,2,1,1]},"stages":{},
                 "space":{"locations":[],"connections":[]}}
                """);
            var game = GameData.Load(data, _ => { })!;
            Assert.True(game.HasGraphics);

            var export = MapExport.Read(SyntheticExport.Write(Path.Combine(root, "export")), SyntheticExport.Header, "test.zip", null);
            var surface = SurfaceMap.Build(export.Surfaces[0], export, game)!;
            var sprite = Assert.Single(surface.Raster[Layers.Graphics], s => s.Kind == ShapeKind.Sprite);
            Assert.Equal((-6.5f, -6.5f, -3.5f, -3.5f), (sprite.X1, sprite.Y1, sprite.X2, sprite.Y2));
            // the belts have no sprite here: their footprint stands in
            Assert.Contains(surface.Raster[Layers.Graphics], s => s.Kind == ShapeKind.Rect);

            // the browser draws them from the game's files: the page gets the files and what lies where
            string output = Path.Combine(root, "map");
            var tiles = TileRenderer.Render(surface, Path.Combine(output, "tiles", "1"), 9, game, _ => { });
            Assert.DoesNotContain("graphics", tiles.Keys);
            HtmlExporter.Export(export, [surface], new Dictionary<int, Dictionary<string, TileSet>> { [1] = tiles }, output, 9, game);
            Assert.True(File.Exists(Path.Combine(output, "sprites", "assembling-machine-1", "0.png")));
            Assert.True(File.Exists(Path.Combine(output, "ground", "grass-1.jpg")));
            // the four chunks around the origin lie in four regions
            string region = File.ReadAllText(Path.Combine(output, "surfaces", "1", "-1_-1.js"));
            Assert.StartsWith("FMR_REGION(1,\"-1_-1\",", region);
            Assert.Contains("-6.5,-6.5", region);
            string page = File.ReadAllText(Path.Combine(output, "surfaces", "1.js"));
            Assert.Contains("\"closeUp\"", page);
            Assert.Contains("sprites/assembling-machine-1/0.png", page);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Belts, heat pipes, machines and reactors are drawn by what the export says they are connected to.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Connected_entities_are_drawn_connected(bool platform)
    {
        string root = TestFiles.TempDirectory();
        try
        {
            string data = Path.Combine(root, "gamedata");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "gamedata.json"), """
                {"format":3,"gameVersion":"2.1.25","chart":{},"names":{},"icons":[],"entityIcons":{},
                 "sprites":{"fast-transport-belt":{"0":[-1,-1,2,2],"4":[-1,-1,2,2],"curve-3-0":[-1,-1,2,2],"start-3":[-1,-1,2,2],"end-0":[-1,-1,2,2]},
                            "splitter":{"0":[-1,-1,2,2],"end-0":[-1,-1,2,2]},
                            "heat-pipe":{"pipe-0-v0":[-0.5,-0.5,1,1],"pipe-5-v0":[-0.5,-0.5,1,1]},
                            "chemical-plant":{"0":[-1.5,-1.5,3,3],"port-2-2":[-0.5,-0.5,1,1],"cover-2":[-0.5,-0.5,1,1]},
                            "stone-wall":{"wall-0-v0":[-0.5,-0.5,1,1],"wall-6-v0":[-0.5,-0.5,1,1],"gate-1":[-0.5,-0.5,1,1],"filling-v0":[-0.4,-0.4,0.8,0.8]}},
                 "tiles":{},"stages":{},"space":{"locations":[],"connections":[]}}
                """);
            string exported = SyntheticExport.Write(Path.Combine(root, "export"));
            string surfaceFile = Path.Combine(exported, "surface-1.txt");
            if (platform)
                File.WriteAllText(surfaceFile, File.ReadAllText(surfaceFile).Replace("\"planet\":\"nauvis\"", "\"platform\":\"Transport\"", StringComparison.Ordinal));
            // enough of them that every variation is asked for, where the game data only has the first
            File.AppendAllLines(surfaceFile, Enumerable.Range(0, 12).Select(i => FormattableString.Invariant($"E\t9\t1\t{i + 0.1}\t28.1\t{i + 0.9}\t28.9\t0\t{i + 0.5}\t28.5\t\tm5"))
                .Prepend("""P	9	heat-pipe	{"type":"heat-pipe","w":1,"h":1}"""));
            File.AppendAllLines(surfaceFile,
            [
                """P	7	fast-transport-belt	{"type":"transport-belt","w":1,"h":1}""",
                "E\t7\t1\t8.1\t8.1\t8.9\t8.9\t4\t8.5\t8.5\t\ts",
                "E\t7\t1\t9.1\t8.1\t9.9\t8.9\t0\t9.5\t8.5\t\tc3 e",
                """P	8	splitter	{"type":"splitter","w":2,"h":1}""",
                "E\t8\t1\t20.1\t8.1\t21.9\t8.9\t0\t21\t8.5\t{\"id\":3}\te1",
                "E\t9\t1\t24.1\t8.1\t24.9\t8.9\t0\t24.5\t8.5\t\tm5",
                """P	10	chemical-plant	{"type":"assembling-machine","w":3,"h":3}""",
                "E\t10\t1\t26.1\t8.1\t28.9\t10.9\t0\t27.5\t9.5\t{\"id\":4}\tp2:-1:2:1:1 p2:1:2:0:2",
                """P	11	stone-wall	{"type":"wall","w":1,"h":1}""",
                "E\t11\t1\t2.1\t20.1\t2.9\t20.9\t0\t2.5\t20.5\t\tm6",
                "E\t11\t1\t3.1\t20.1\t3.9\t20.9\t0\t3.5\t20.5\t\tm12 g2",
                "E\t11\t1\t2.1\t21.1\t2.9\t21.9\t0\t2.5\t21.5\t\tm3",
                "E\t11\t1\t3.1\t21.1\t3.9\t21.9\t0\t3.5\t21.5\t\tm9",
            ]);
            var export = MapExport.Read(exported, SyntheticExport.Header, "test.zip", null);
            var surface = SurfaceMap.Build(export.Surfaces[0], export, GameData.Load(data, _ => { })!)!;
            var sprites = surface.Raster[Layers.Graphics].Where(s => s.Kind == ShapeKind.Sprite)
                .Select(s => (s.Icon, (s.X1 + s.X2) / 2, (s.Y1 + s.Y2) / 2)).ToList();

            // a belt that starts in the open, and the next one curving to the north, where it ends
            Assert.Contains(("fast-transport-belt/4", 8.5f, 8.5f), sprites);
            Assert.Contains(("fast-transport-belt/start-3", 7.5f, 8.5f), sprites);
            Assert.Contains(("fast-transport-belt/curve-3-0", 9.5f, 8.5f), sprites);
            Assert.Contains(("fast-transport-belt/end-0", 9.5f, 7.5f), sprites);
            // only the right side of the splitter leads nowhere
            Assert.Equal(("splitter/end-0", 21.5f, 7.5f), Assert.Single(sprites, s => s.Icon == "splitter/end-0"));
            Assert.Contains(("heat-pipe/pipe-5-v0", 24.5f, 8.5f), sprites);
            Assert.Equal(13, sprites.Count(s => s.Icon == "heat-pipe/pipe-5-v0"));
            // a cover on the open connection only, the pipe where the machine has a picture for that fluid box
            Assert.Equal(("chemical-plant/cover-2", 28.5f, 11.5f), Assert.Single(sprites, s => s.Icon == "chemical-plant/cover-2"));
            Assert.Equal(("chemical-plant/port-2-2", 28.5f, 11.5f), Assert.Single(sprites, s => s.Icon == "chemical-plant/port-2-2"));
            // the corner of a square of walls, its filled middle, and a gate to the east
            Assert.Contains(("stone-wall/wall-6-v0", 2.5f, 20.5f), sprites);
            Assert.Contains(("stone-wall/gate-1", 3.5f, 20.5f), sprites);
            Assert.Single(sprites, s => s.Icon == "stone-wall/filling-v0");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>An inserter or splitter can filter by quality alone: such a filter has no item, and once made every render fail.</summary>
    [Fact]
    public void Filters_by_quality_alone_are_shown()
    {
        string root = TestFiles.TempDirectory();
        try
        {
            string exported = SyntheticExport.Write(Path.Combine(root, "export"));
            File.AppendAllLines(Path.Combine(exported, "surface-1.txt"),
            [
                """P	7	bulk-inserter	{"type":"inserter","friendly":[0,96,145],"w":1,"h":1}""",
                """E	7	1	8.35	8.35	8.65	8.65	0	8.5	8.5	{"id":9,"filters":["iron-plate",{"quality":"normal","comparator":"="},{"quality":"rare","comparator":">="}]}""",
            ]);
            var export = MapExport.Read(exported, SyntheticExport.Header, "test.zip", null);
            var surface = SurfaceMap.Build(export.Surfaces[0], export, GameData.Empty)!;
            var inserter = Assert.Single(surface.Inspect, i => i.Name == "Bulk inserter");
            Assert.Contains(inserter.Details, row => row[0] == "Filters" && row[1] == "Iron plate, Normal quality, ≥ Rare quality");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_terrain_has_the_colour_of_each_tile()
    {
        string root = TestFiles.TempDirectory();
        try
        {
            var export = MapExport.Read(SyntheticExport.Write(Path.Combine(root, "export")), SyntheticExport.Header, "test.zip", null);
            var surface = SurfaceMap.Build(export.Surfaces[0], export, GameData.Empty)!;
            TileRenderer.Render(surface, Path.Combine(root, "tiles"), 9, GameData.Empty, _ => { });

            // zoom 5: one pixel per game tile; the tile -1/-1 covers game tiles -256 to -1
            using var image = SkiaSharp.SKBitmap.Decode(Path.Combine(root, "tiles", "terrain", "5", "-1", "-1.png"));
            Assert.Equal(new SkiaSharp.SKColor(51, 83, 95), image.GetPixel(256 - 32, 256 - 32));   // water at the chunk's top
            Assert.Equal(new SkiaSharp.SKColor(55, 83, 35), image.GetPixel(255, 255));             // grass
            Assert.Equal(SkiaSharp.SKColors.Transparent.Alpha, image.GetPixel(0, 0).Alpha);         // not charted
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
