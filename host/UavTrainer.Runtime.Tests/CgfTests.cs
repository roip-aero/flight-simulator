using System.Buffers.Binary;
using System.IO.Compression;
using UavTrainer.Dis;
using UavTrainer.Lessons;
using UavTrainer.Mavlink;
using UavTrainer.Runtime;

namespace UavTrainer.Runtime.Tests;

sealed class Flat(double height) : ITerrainHeight
{
    public double? HeightAt(double lat, double lon) => height;
}

sealed class CollectingDis : IDisPublisher
{
    public List<DisEntityState> Sent = new();
    public void Publish(DisEntityState state) => Sent.Add(state);
}

public class CgfTests
{
    // Two legs: 1 km north, then about 940 m east.
    static readonly GeoPoint[] Route = [new(32.40, -111.20), new(32.408983, -111.20), new(32.408983, -111.19)];

    static CgfEntity Truck(CgfTrigger trigger) => new(Guid.NewGuid(), "Truck 1", CgfModel.Truck, Route, 10, trigger);

    static GcsLive Uav(int gcs, double lat, double lon) => new(gcs, new GcsTelemetry { LatitudeDeg = lat, LongitudeDeg = lon }, false);

    [Fact]
    public void Time_trigger_drives_the_route_on_the_terrain_and_stops_at_the_end()
    {
        var run = new CgfRunner([Truck(new CgfTrigger(AtSeconds: 60))], new Flat(600), 0);

        Assert.Empty(run.Update(59, []));
        var s = run.States.Single();
        Assert.Equal((CgfStatus.Waiting, 32.40, 600.0), (s.Status, s.LatitudeDeg, s.AltitudeMslM));

        // 50 s after the trigger time (not after the tick that noticed it): 500 m up the first leg
        Assert.Equal(CgfStatus.Moving, Assert.Single(run.Update(110, [])).Status);
        s = run.States.Single();
        Assert.Equal(32.40449, s.LatitudeDeg, 4);
        Assert.Equal(0, s.HeadingDeg, 1);
        Assert.Equal(10, s.SpeedMps);

        run.Update(60 + 130, []); // 300 m into the second leg
        s = run.States.Single();
        Assert.Equal(32.408983, s.LatitudeDeg, 6);
        Assert.Equal(90, s.HeadingDeg, 1);

        Assert.Equal(CgfStatus.Arrived, Assert.Single(run.Update(1000, [])).Status);
        s = run.States.Single();
        Assert.Equal((-111.19, 0.0), (s.LongitudeDeg, s.SpeedMps));
    }

    [Fact]
    public void Range_trigger_waits_for_the_named_uav_to_come_near()
    {
        var run = new CgfRunner([Truck(new CgfTrigger(CgfTriggerKind.UavWithinRange, RangeKm: 2, GcsNumber: 2))], null, 619);

        run.Update(10, [Uav(1, 32.40, -111.20), Uav(2, 32.45, -111.20), Uav(2, 0, 0)]);
        Assert.Equal(CgfStatus.Waiting, run.States.Single().Status);
        Assert.Equal(619, run.States.Single().AltitudeMslM);

        run.Update(100, [Uav(2, 32.385, -111.20)]); // 1.7 km south
        run.Update(120, []); // keeps going after the UAV leaves
        var s = run.States.Single();
        Assert.Equal(CgfStatus.Moving, s.Status);
        Assert.Equal(32.40180, s.LatitudeDeg, 4); // 200 m after 20 s
    }

    [Fact]
    public async Task Class_moves_entities_records_them_and_publishes_them_to_dis()
    {
        using var e = new Env();
        var lesson = Env.Lesson() with { CgfEntities = [Truck(new CgfTrigger(AtSeconds: 5))] };
        var cls = e.NewClass(lesson, gcs: 1);
        var recordings = new RecordingStore(Path.Combine(e.Dir, "rt.db"));
        var dis = new CollectingDis();
        await using var rt = new ClassRuntime(cls, e.Factory, e.Effects, e.Store, e.Clock(), terrain: new Flat(600));
        await using var recorder = new ClassRecorder(rt, recordings); // loops not started: the test drives them
        await using var feed = new ClassDisFeed(rt, dis);
        await rt.StartAsync();
        e.Factory.Started.Single().Telemetry = new GcsTelemetry { LatitudeDeg = 32.41, LongitudeDeg = -111.21, VelocityNorthMps = 20 };
        Assert.Equal(CgfStatus.Waiting, rt.Live().Entities.Single().Status);

        e.Now = TimeSpan.FromSeconds(25);
        await rt.TickAsync();
        Assert.Contains(rt.Events, ev => ev.Kind == "cgf-moving" && ev.Detail == "Truck 1");
        recorder.Sample();
        recorder.Flush();
        feed.Publish();

        var recorded = Assert.Single(recordings.Read(cls.Id).Entities);
        Assert.Equal(("Truck 1", CgfModel.Truck, 600.0), (recorded.Name, recorded.Model, recorded.AltitudeMslM));
        Assert.Equal([(ushort)1, (ushort)101], dis.Sent.Select(x => x.EntityNumber));
        Assert.Equal(20, dis.Sent[0].VelocityNorthMps);
        Assert.Equal(10, dis.Sent[1].VelocityNorthMps, 3);

        await rt.PauseAsync();
        dis.Sent.Clear();
        feed.Publish();
        Assert.All(dis.Sent, x => Assert.Equal(0, x.VelocityNorthMps));

        await rt.EndAsync();
        dis.Sent.Clear();
        feed.Publish();
        Assert.Empty(dis.Sent);
    }

    [Fact]
    public void Terrain_height_is_read_from_the_most_detailed_quantized_mesh_tile()
    {
        var root = Directory.CreateTempSubdirectory("terrain").FullName;
        try
        {
            // Level 0, eastern tile: flat 100 m. Level 1: a slope from 500 m in the west to 700 m in the east.
            Write(root, 0, 1, 0, 100, 100);
            Write(root, 1, 2, 1, 500, 700); // lon 0..90, lat 0..90
            var terrain = new QuantizedMeshTerrain(root);

            Assert.Equal(550, terrain.HeightAt(45, 22.5)!.Value, 1);
            Assert.Equal(100, terrain.HeightAt(-45, 22.5)!.Value, 1); // only the coarse tile covers this
            Assert.Null(terrain.HeightAt(0, -90)); // western hemisphere: no tile at all
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>A two-triangle tile, gzipped like cesium-terrain-builder's.</summary>
    static void Write(string root, int z, int x, int y, float west, float east)
    {
        var b = new MemoryStream();
        var w = new BinaryWriter(b);
        w.Write(new byte[24]);
        w.Write(west);
        w.Write(east);
        w.Write(new byte[56]);
        w.Write(4u);
        // corners: SW, SE, NW, NE
        foreach (var values in new[] { new[] { 0, 32767, 0, 32767 }, [0, 0, 32767, 32767], [0, east == west ? 0 : 32767, 0, east == west ? 0 : 32767] })
        {
            int last = 0;
            foreach (var v in values)
            {
                int d = v - last;
                last = v;
                w.Write((ushort)((d << 1) ^ (d >> 31)));
            }
        }
        w.Write(2u);
        int highest = 0;
        foreach (var index in new[] { 0, 1, 2, 2, 1, 3 })
        {
            w.Write((ushort)(highest - index));
            if (index == highest) highest++;
        }

        var dir = Directory.CreateDirectory(Path.Combine(root, z.ToString(), x.ToString())).FullName;
        using var file = new GZipStream(File.Create(Path.Combine(dir, $"{y}.terrain")), CompressionLevel.Fastest);
        file.Write(b.ToArray());
    }
}

public class SitlHomeAltitudeTests
{
    static readonly UavTrainer.Lessons.HomePosition Home = new("KAVQ", 32.4113, -111.2183, 619, 120);

    [Fact]
    public void Home_sits_on_the_map_only_when_sitl_flies_over_the_same_terrain()
    {
        var files = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.Equal(619, SitlGcsSessionFactory.HomeAltitude(Home, files, new Flat(615.6)));
            File.WriteAllText(Path.Combine(files, "N32W112.DAT"), "");
            Assert.Equal(615.6, SitlGcsSessionFactory.HomeAltitude(Home, files, new Flat(615.6)));
            Assert.Equal(619, SitlGcsSessionFactory.HomeAltitude(Home, files, null));
        }
        finally { Directory.Delete(files, recursive: true); }
    }
}
