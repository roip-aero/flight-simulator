using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using UavTrainer.Cigi;
using UavTrainer.Dis;
using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

public sealed record InjectRequest(int GcsNumber, MalfunctionKind Kind, int? MotorIndex = null, double? DurationSeconds = null);

public static class RuntimeEndpoints
{
    /// <summary>
    /// Config: <c>Sitl:Root</c> (default <c>../../sitl</c> from the host's content root), <c>Sitl:Executable</c>,
    /// and <c>Gcs:Qgc:{n}</c> = "ip:port" for GCS n's QGC (default 127.0.0.1, UDP 14550 + n - 1).
    /// <c>Gcs:Ig:{n}</c> = "ip:port" is where GCS n's IG listens for CIGI; without it nothing is sent for that GCS.
    /// DIS output is off unless <c>Dis:Enabled</c> is true; <c>Dis:Address</c> (default broadcast), <c>Dis:Port</c> (3000)
    /// and <c>Dis:ExerciseId</c> (1) say where it goes. Ground heights come from <c>Tiles:Root</c>/terrain, and
    /// SITL's own terrain from <c>Sitl:Terrain</c> (default <c>Tiles:Root</c>/sitl).
    /// </summary>
    public static IServiceCollection AddRuntime(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IGcsSessionFactory>(sp =>
        {
            var env = sp.GetRequiredService<IHostEnvironment>();
            var root = Path.GetFullPath(config["Sitl:Root"] ?? "../../sitl", env.ContentRootPath);
            IPEndPoint QgcFor(int gcsNumber) =>
                IPEndPoint.TryParse(config[$"Gcs:Qgc:{gcsNumber}"] ?? "", out var ep) ? ep : new IPEndPoint(IPAddress.Loopback, 14550 + gcsNumber - 1);
            var terrain = config["Sitl:Terrain"] is { } path
                ? Path.GetFullPath(path, env.ContentRootPath)
                : Path.Combine(TilesRoot(config, env), "sitl");
            return new SitlGcsSessionFactory(new SitlGcsOptions(root, QgcFor, config["Sitl:Executable"],
                terrain, sp.GetRequiredService<ITerrainHeight>()));
        });
        services.AddSingleton<ICigiLink>(_ => new UdpCigiLink(n =>
            IPEndPoint.TryParse(config[$"Gcs:Ig:{n}"] ?? "", out var ep) && ep.Port != 0 ? ep : null));
        services.AddSingleton<IMalfunctionEffects>(sp => new CompositeMalfunctionEffects(
            new DatalinkMalfunctionEffects(), new SitlMalfunctionEffects(), new CameraMalfunctionEffects(sp.GetRequiredService<ICigiLink>())));
        services.AddSingleton<IWeatherEffects, SitlWindEffects>();
        services.AddSingleton(new RecordingStore(config["Data:Path"] ?? "data/uavtrainer.db"));
        services.AddSingleton<IDisPublisher>(_ => bool.TryParse(config["Dis:Enabled"], out var on) && on
            ? new OpenDisPublisher(new DisOptions(
                ExerciseId: byte.TryParse(config["Dis:ExerciseId"], out var exercise) ? exercise : (byte)1,
                Address: config["Dis:Address"] ?? "255.255.255.255",
                Port: int.TryParse(config["Dis:Port"], out var port) ? port : 3000))
            : new NullDisPublisher());
        services.AddSingleton<ITerrainHeight>(sp => new QuantizedMeshTerrain(Path.Combine(
            TilesRoot(config, sp.GetRequiredService<IHostEnvironment>()), "terrain")));
        services.AddSingleton<ClassRegistry>();
        services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
        services.AddHostedService<ClassBroadcaster>();
        return services;
    }

    static string TilesRoot(IConfiguration config, IHostEnvironment env) =>
        Path.GetFullPath(config["Tiles:Root"] ?? "../../terrain/out", env.ContentRootPath);

    public static IEndpointRouteBuilder MapRuntimeApi(this IEndpointRouteBuilder app)
    {
        app.MapHub<ClassHub>("/hubs/class");
        // Lets a reloaded instructor app find the class that is still running.
        app.MapGet("/api/live", (ClassRegistry reg) => reg.Live.Select(r => r.Live()));

        var g = app.MapGroup("/api/classes/{id:guid}");

        g.MapPost("start", async (Guid id, ClassRegistry reg, CancellationToken ct) =>
            await Guard(async () => Results.Ok((await reg.StartAsync(id, ct)).Live())));

        g.MapPost("pause", async (Guid id, ClassRegistry reg, CancellationToken ct) =>
            await Live(id, reg, async r => await r.PauseAsync(ct)));

        g.MapPost("resume", async (Guid id, ClassRegistry reg, CancellationToken ct) =>
            await Live(id, reg, async r => await r.ResumeAsync(ct)));

        g.MapPost("end", async (Guid id, ClassRegistry reg, CancellationToken ct) =>
            await reg.EndAsync(id, ct) is { } c ? Results.Ok(c) : Results.NotFound());

        g.MapGet("live", (Guid id, ClassRegistry reg) =>
            reg.Get(id) is { } r ? Results.Ok(r.Live()) : Results.NotFound());

        g.MapGet("events", (Guid id, ClassRegistry reg) =>
            reg.Get(id) is { } r ? Results.Ok(r.Events) : Results.NotFound());

        // Works for live and ended classes: it is what the debrief replays.
        g.MapGet("recording", (Guid id, ClassRegistry reg) =>
            reg.Recording(id) is { } rec ? Results.Ok(rec) : Results.NotFound());

        g.MapPost("malfunctions", async (Guid id, InjectRequest body, ClassRegistry reg, CancellationToken ct) =>
        {
            if (reg.Get(id) is not { } r) return Results.NotFound();
            return await Guard(async () =>
            {
                var m = await r.InjectAsync(body.GcsNumber, body.Kind, body.MotorIndex, body.DurationSeconds, ct);
                return Results.Created($"/api/classes/{id}/live", m);
            });
        });

        g.MapDelete("malfunctions/{activeId:guid}", async (Guid id, Guid activeId, ClassRegistry reg, CancellationToken ct) =>
        {
            if (reg.Get(id) is not { } r) return Results.NotFound();
            return await Guard(async () => await r.ClearAsync(activeId, ct) ? Results.NoContent() : Results.NotFound());
        });

        g.MapPut("weather", async (Guid id, Weather body, ClassRegistry reg, CancellationToken ct) =>
            await Live(id, reg, async r => await r.SetWeatherAsync(body, ct)));

        return app;
    }

    static async Task<IResult> Live(Guid id, ClassRegistry reg, Func<ClassRuntime, Task> action)
    {
        if (reg.Get(id) is not { } r) return Results.NotFound();
        return await Guard(async () => { await action(r); return Results.Ok(r.Live()); });
    }

    static async Task<IResult> Guard(Func<Task<IResult>> run)
    {
        try { return await run(); }
        catch (KeyNotFoundException e) { return Results.NotFound(new { errors = new[] { e.Message } }); }
        catch (InvalidOperationException e) { return Results.Conflict(new { errors = new[] { e.Message } }); }
        catch (ArgumentException e) { return Results.BadRequest(new { errors = new[] { e.Message } }); }
    }
}
