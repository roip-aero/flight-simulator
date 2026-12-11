using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace UavTrainer.Lessons;

public static class LessonEndpoints
{
    /// <summary>Registers the store (config key <c>Data:Path</c>, default <c>data/uavtrainer.db</c>) and enum-as-string JSON.</summary>
    public static IServiceCollection AddLessons(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(new LessonStore(config["Data:Path"] ?? "data/uavtrainer.db"));
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
        return services;
    }

    public static IEndpointRouteBuilder MapLessonApi(this IEndpointRouteBuilder app)
    {
        var lessons = app.MapGroup("/api/lessons");

        lessons.MapGet("", (LessonStore s) => s.ListLessons());

        lessons.MapGet("{id:guid}", (Guid id, LessonStore s) =>
            s.GetLesson(id) is { } l ? Results.Ok(l) : Results.NotFound());

        lessons.MapPost("", (Lesson body, LessonStore s) =>
        {
            var lesson = body with { Id = Guid.NewGuid() };
            return Save(lesson, s, created: true);
        });

        lessons.MapPut("{id:guid}", (Guid id, Lesson body, LessonStore s) =>
            s.GetLesson(id) is null ? Results.NotFound() : Save(body with { Id = id }, s, created: false));

        lessons.MapDelete("{id:guid}", (Guid id, LessonStore s) =>
            s.DeleteLesson(id) ? Results.NoContent() : Results.NotFound());

        lessons.MapGet("{id:guid}/export", (Guid id, LessonStore s) =>
        {
            if (s.GetLesson(id) is not { } l) return Results.NotFound();
            var file = new LessonExport(LessonExport.Current, l);
            var json = System.Text.Json.JsonSerializer.Serialize(file, LessonJson.Options);
            var name = string.Concat(l.Name.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')).Trim('-');
            return Results.File(System.Text.Encoding.UTF8.GetBytes(json), "application/json", $"{(name.Length == 0 ? "lesson" : name)}.lesson.json");
        });

        // Import always creates a new lesson, so importing twice never overwrites.
        lessons.MapPost("import", (LessonExport body, LessonStore s) =>
        {
            if (body.SchemaVersion != LessonExport.Current)
                return Results.BadRequest(new { errors = new[] { $"Unsupported schema version {body.SchemaVersion}; expected {LessonExport.Current}." } });
            if (body.Lesson is null) return Results.BadRequest(new { errors = new[] { "Lesson is missing." } });
            return Save(body.Lesson with { Id = Guid.NewGuid() }, s, created: true);
        });

        var classes = app.MapGroup("/api/classes");

        classes.MapGet("", (LessonStore s) => s.ListClasses());

        classes.MapGet("{id:guid}", (Guid id, LessonStore s) =>
            s.GetClass(id) is { } c ? Results.Ok(c) : Results.NotFound());

        classes.MapPost("", (CreateClassRequest body, LessonStore s) =>
        {
            if (s.GetLesson(body.LessonId) is not { } lesson) return Results.BadRequest(new { errors = new[] { "Unknown lesson." } });
            if (body.SeatCount is < 1 or > LessonValidator.MaxSeats)
                return Results.BadRequest(new { errors = new[] { $"Seat count must be 1..{LessonValidator.MaxSeats}." } });

            var seats = Enumerable.Range(1, body.SeatCount).Select(n => new ClassSeat(n, SitlInstance: n - 1, SysId: n)).ToList();
            var cls = new TrainingClass(Guid.NewGuid(), lesson.Id, lesson, seats, ClassState.Created, DateTime.UtcNow, null, null);
            s.SaveClass(cls);
            return Results.Created($"/api/classes/{cls.Id}", cls);
        });

        classes.MapPost("{id:guid}/end", (Guid id, LessonStore s) =>
        {
            if (s.GetClass(id) is not { } c) return Results.NotFound();
            if (c.State == ClassState.Ended) return Results.Ok(c);
            var ended = c with { State = ClassState.Ended, EndedUtc = DateTime.UtcNow };
            s.SaveClass(ended);
            return Results.Ok(ended);
        });

        return app;
    }

    static IResult Save(Lesson lesson, LessonStore store, bool created)
    {
        var errors = LessonValidator.Validate(lesson);
        if (errors.Count > 0) return Results.BadRequest(new { errors });
        store.SaveLesson(lesson);
        return created ? Results.Created($"/api/lessons/{lesson.Id}", lesson) : Results.Ok(lesson);
    }
}

public sealed record CreateClassRequest(Guid LessonId, int SeatCount);
