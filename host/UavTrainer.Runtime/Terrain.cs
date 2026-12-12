using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;

namespace UavTrainer.Runtime;

/// <summary>Ground height for CGF entities.</summary>
public interface ITerrainHeight
{
    /// <summary>Metres AMSL, or null where there is no terrain data.</summary>
    double? HeightAt(double latitudeDeg, double longitudeDeg);
}

/// <summary>
/// Reads ground height from the same quantized-mesh tiles the instructor app and the IG draw
/// (EPSG:4326, TMS rows counted from the south), using the most detailed tile that covers the point.
/// </summary>
public sealed class QuantizedMeshTerrain(string terrainRoot) : ITerrainHeight
{
    const int MaxLevel = 20;

    readonly ConcurrentDictionary<(int Z, int X, int Y), Tile?> _tiles = new();

    public double? HeightAt(double latitudeDeg, double longitudeDeg)
    {
        if (!Directory.Exists(terrainRoot)) return null;
        for (int z = MaxLevel; z >= 0; z--)
        {
            double size = 180.0 / (1 << z); // tiles are square in degrees: two across the world at level 0
            double fx = (longitudeDeg + 180) / size, fy = (latitudeDeg + 90) / size;
            int x = (int)Math.Floor(fx), y = (int)Math.Floor(fy);
            if (_tiles.GetOrAdd((z, x, y), Load) is not { } tile) continue;
            var h = tile.Sample((fx - x) * 32767, (fy - y) * 32767);
            // Outside the source DEM the tiles hold nodata (-9999) or a fill of exactly 0. Marana has no real 0 m ground.
            return h is < -1000 or 0 ? null : h;
        }
        return null;
    }

    Tile? Load((int Z, int X, int Y) key)
    {
        var path = Path.Combine(terrainRoot, key.Z.ToString(), key.X.ToString(), $"{key.Y}.terrain");
        if (!File.Exists(path)) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes is [0x1f, 0x8b, ..])
            {
                using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                using var plain = new MemoryStream();
                gz.CopyTo(plain);
                bytes = plain.ToArray();
            }
            return Tile.Parse(bytes);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            return null; // a damaged tile: fall back to a coarser one
        }
    }

    sealed record Tile(int[] U, int[] V, double[] Height, int[] Indices)
    {
        public static Tile Parse(ReadOnlySpan<byte> b)
        {
            // Header: centre (3 doubles), min and max height (floats), bounding sphere (4 doubles), horizon point (3 doubles).
            float min = BinaryPrimitives.ReadSingleLittleEndian(b[24..]), max = BinaryPrimitives.ReadSingleLittleEndian(b[28..]);
            int count = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(b[88..]));
            int at = 92;

            var u = ReadDeltas(b, ref at, count);
            var v = ReadDeltas(b, ref at, count);
            var h = ReadDeltas(b, ref at, count);

            bool wide = count > 65536;
            int indexSize = wide ? 4 : 2;
            at = (at + indexSize - 1) / indexSize * indexSize;
            int triangles = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(b[at..]));
            at += 4;
            var indices = new int[checked(triangles * 3)];
            int highest = 0;
            for (int i = 0; i < indices.Length; i++, at += indexSize)
            {
                int code = wide ? (int)BinaryPrimitives.ReadUInt32LittleEndian(b[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
                indices[i] = highest - code; // high-water-mark encoding
                if (code == 0) highest++;
            }
            return new Tile(u, v, Array.ConvertAll(h, x => min + (max - min) * (x / 32767.0)), indices);
        }

        static int[] ReadDeltas(ReadOnlySpan<byte> b, ref int at, int count)
        {
            var values = new int[count];
            int value = 0;
            for (int i = 0; i < count; i++, at += 2)
            {
                int z = BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
                value += (z >> 1) ^ -(z & 1); // zig-zag
                values[i] = value;
            }
            return values;
        }

        public double? Sample(double u, double v)
        {
            const double Slack = -1e-6;
            for (int i = 0; i < Indices.Length; i += 3)
            {
                int a = Indices[i], b = Indices[i + 1], c = Indices[i + 2];
                double det = (double)(V[b] - V[c]) * (U[a] - U[c]) + (double)(U[c] - U[b]) * (V[a] - V[c]);
                if (det == 0) continue;
                double wa = ((V[b] - V[c]) * (u - U[c]) + (U[c] - U[b]) * (v - V[c])) / det;
                double wb = ((V[c] - V[a]) * (u - U[c]) + (U[a] - U[c]) * (v - V[c])) / det;
                double wc = 1 - wa - wb;
                if (wa >= Slack && wb >= Slack && wc >= Slack) return wa * Height[a] + wb * Height[b] + wc * Height[c];
            }
            return null;
        }
    }
}
