using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

public sealed record InjectRequest(int Seat, MalfunctionKind Kind, int? MotorIndex = null, double? DurationSeconds = null);

public static class RuntimeEndpoints
{
    /// <summary>
    /// Config: <c>Sitl:Root</c> (default <c>../../sitl</c> from the host's content root), <c>Sitl:Executable</c>,
    /// and <c>Seats:Qgc:{n}</c> = "ip:port" for seat n's QGC (default 127.0.0.1, UDP 14550 + n - 1).
    /// </summary>
    public static IServiceCollection AddRuntime(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<ISeatSessionFactory>(sp =>
        {
            var env = sp.GetRequiredService<IHostEnvironment>();
            var root = Path.GetFullPath(config["Sitl:Root"] ?? "../../sitl", env.ContentRootPath);
            IPEndPoint QgcFor(int seat) =>
                IPEndPoint.TryParse(config[$"Seats:Qgc:{seat}"] ?? "", out var ep) ? ep : new IPEndPoint(IPAddress.Loopback, 14550 + seat - 1);
            return new SitlSeatSessionFactory(new SitlSeatOptions(root, QgcFor, config["Sitl:Executable"]));
        });
        services.AddSingleton<IMalfunctionEffects>(new CompositeMalfunctionEffects(new DatalinkMalfunctionEffects(), new SitlMalfunctionEffects()));
        services.AddSingleton<IWeatherEffects, SitlWindEffects>();
        services.AddSingleton<ClassRegistry>();
        return services;
    }

    public static IEndpointRouteBuilder MapRuntimeApi(this IEndpointRouteBuilder app)
    {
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

        g.MapPost("malfunctions", async (Guid id, InjectRequest body, ClassRegistry reg, CancellationToken ct) =>
        {
            if (reg.Get(id) is not { } r) return Results.NotFound();
            return await Guard(async () =>
            {
                var m = await r.InjectAsync(body.Seat, body.Kind, body.MotorIndex, body.DurationSeconds, ct);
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
