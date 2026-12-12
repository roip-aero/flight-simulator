using System.Text.Json;
using UavTrainer.Lessons;

namespace UavTrainer.Lessons.Tests;

/// <summary>The lesson shipped for the demo (acceptance script in docs/demo-spec.md).</summary>
public class DemoLessonTests
{
    static Lesson Load()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "UavTrainer.slnx"))) dir = dir.Parent;
        var json = File.ReadAllText(Path.Combine(dir.FullName, "lessons", "find-the-truck.lesson.json"));
        var file = JsonSerializer.Deserialize<LessonExport>(json, LessonJson.Options)!;
        Assert.Equal(LessonExport.Current, file.SchemaVersion);
        return file.Lesson;
    }

    [Fact]
    public void Imports_cleanly() => Assert.Empty(LessonValidator.Validate(Load()));

    [Fact]
    public void Has_what_the_acceptance_script_needs()
    {
        var lesson = Load();
        Assert.Equal(8, lesson.Weather.WindSpeedMps);
        var truck = Assert.Single(lesson.CgfEntities);
        Assert.Equal(CgfModel.Truck, truck.Model);
        var gps = Assert.Single(lesson.Malfunctions, m => m.Kind == MalfunctionKind.GpsLoss);
        Assert.Equal(360, gps.AtSeconds);
        // Without an end, the later return-to-home has no position to fly by.
        Assert.NotNull(gps.DurationSeconds);
        Assert.Single(lesson.Malfunctions, m => m.Kind == MalfunctionKind.DatalinkLoss && m.AtSeconds is null);
    }
}
