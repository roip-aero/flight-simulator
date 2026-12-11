using System.Text.Json;
using System.Text.Json.Serialization;

namespace UavTrainer.Lessons;

public static class LessonJson
{
    public static readonly JsonSerializerOptions Options = Create();

    static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = false };
        o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }
}
