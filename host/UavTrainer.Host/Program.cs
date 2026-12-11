using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using UavTrainer.Lessons;
using UavTrainer.Runtime;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSignalR();
builder.Services.AddLessons(builder.Configuration);
builder.Services.AddRuntime(builder.Configuration);

var app = builder.Build();

// Local terrain/imagery tiles (built by terrain/), shared by the instructor app and every IG.
// Layout: <TilesRoot>/terrain/layer.json + quantized-mesh, <TilesRoot>/imagery/{z}/{x}/{y}.png
var tilesRoot = Path.GetFullPath(builder.Configuration["Tiles:Root"] ?? "../../terrain/out",
                                 builder.Environment.ContentRootPath);
var hasTerrain = File.Exists(Path.Combine(tilesRoot, "terrain", "layer.json"));
var imagery = ImageryExtent.Scan(Path.Combine(tilesRoot, "imagery"));
var hasImagery = imagery is not null;

if (Directory.Exists(tilesRoot))
{
    var types = new FileExtensionContentTypeProvider();
    types.Mappings[".terrain"] = "application/vnd.quantized-mesh";
    app.UseStaticFiles(new StaticFileOptions
    {
        RequestPath = "/tiles",
        FileProvider = new PhysicalFileProvider(tilesRoot),
        ContentTypeProvider = types,
        OnPrepareResponse = ctx =>
        {
            // cesium-terrain-builder writes gzip-compressed .terrain files.
            if (ctx.File.Name.EndsWith(".terrain") && IsGzip(ctx.File))
                ctx.Context.Response.Headers.ContentEncoding = "gzip";
        },
    });
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/health", () => new { status = "ok", terrain = hasTerrain, imagery });
app.MapHub<ClassHub>("/hubs/class");
app.MapLessonApi();
app.MapRuntimeApi();
app.MapFallbackToFile("index.html");

app.Logger.LogInformation("Tiles root {Root} (terrain: {Terrain}, imagery: {Imagery})",
                          tilesRoot, hasTerrain, hasImagery);
app.Run();

static bool IsGzip(IFileInfo file)
{
    using var s = file.CreateReadStream();
    return s.ReadByte() == 0x1f && s.ReadByte() == 0x8b;
}

/// <summary>
/// Zoom range and footprint (degrees) of the local XYZ imagery pyramid, read from its folders.
/// Cesium needs this to request only tiles that exist.
/// </summary>
public sealed record ImageryExtent(int MinZoom, int MaxZoom, double West, double South, double East, double North)
{
    public static ImageryExtent? Scan(string root)
    {
        if (!Directory.Exists(root)) return null;
        var zooms = Directory.GetDirectories(root)
            .Select(d => int.TryParse(Path.GetFileName(d), out var z) ? z : -1)
            .Where(z => z >= 0).Order().ToList();
        if (zooms.Count == 0) return null;

        // Bounds from the coarsest level: fewest files, same footprint.
        var z0 = zooms[0];
        var tiles = Directory.GetDirectories(Path.Combine(root, z0.ToString()))
            .SelectMany(xDir => Directory.GetFiles(xDir).Select(f => (
                X: int.Parse(Path.GetFileName(xDir)),
                Y: int.Parse(Path.GetFileNameWithoutExtension(f)))))
            .ToList();
        if (tiles.Count == 0) return null;

        double n = 1 << z0;
        double Lon(int x) => x / n * 360 - 180;
        double Lat(int y) => Math.Atan(Math.Sinh(Math.PI * (1 - 2 * y / n))) * 180 / Math.PI;
        return new ImageryExtent(z0, zooms[^1],
            West: Lon(tiles.Min(t => t.X)), South: Lat(tiles.Max(t => t.Y) + 1),
            East: Lon(tiles.Max(t => t.X) + 1), North: Lat(tiles.Min(t => t.Y)));
    }
}

/// <summary>Live channel between the host and the instructor app (telemetry out, commands in).</summary>
public sealed class ClassHub : Microsoft.AspNetCore.SignalR.Hub;
