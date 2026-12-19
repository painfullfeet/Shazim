using System.IO.Compression;
using System.Text.Json.Serialization;

namespace Shazim.Core.Radio;

/// <summary>A country of Radio Browser's catalogue ("json/countries").</summary>
public sealed class RadioCountry
{
    [JsonPropertyName("iso_3166_1")] public string Code { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("stationcount")] public int Stations { get; set; }

    /// <summary>
    /// One entry per two-letter code (the service sometimes lists a country twice under two
    /// names): counts added, the name of the bigger entry kept, the most stations first.
    /// </summary>
    public static List<RadioCountry> Merge(IEnumerable<RadioCountry> countries) => countries
        .Where(c => c.Code.Trim().Length == 2 && c.Stations > 0)
        .GroupBy(c => c.Code.Trim().ToUpperInvariant())
        .Select(g => new RadioCountry
        {
            Code = g.Key,
            Name = g.OrderByDescending(c => c.Stations).First().Name.Trim(),
            Stations = g.Sum(c => c.Stations),
        })
        .OrderByDescending(c => c.Stations).ThenBy(c => c.Code, StringComparer.Ordinal)
        .ToList();
}

/// <summary>A dot of the globe: the stations of one town (stations a few kilometres apart).</summary>
public sealed class RadioPlace
{
    public double Lat { get; init; }
    public double Lon { get; init; }
    public string CountryCode { get; init; } = "";
    public string Country { get; init; } = "";
    /// <summary>The region most stations of the place give, else the country.</summary>
    public string Name { get; internal set; } = "";
    /// <summary>The most played first.</summary>
    public List<RadioStation> Stations { get; } = new();

    /// <summary>Kilometres within which stations join the same place.</summary>
    public const double JoinKm = 12;

    /// <summary>
    /// Groups stations into places: the most played station of a town gives its position, the
    /// others within <see cref="JoinKm"/> join it. Stations without a position are left out.
    /// </summary>
    public static List<RadioPlace> Group(IEnumerable<RadioStation> stations)
    {
        const double cell = 0.25; // degrees; JoinKm is under a cell of latitude
        const int lonCells = (int)(360 / cell);
        var grid = new Dictionary<(int, int), List<RadioPlace>>();
        var places = new List<RadioPlace>();
        foreach (var s in stations.Where(s => s.HasPosition).OrderByDescending(s => s.ClickCount))
        {
            double lat = s.Lat!.Value, lon = s.Lon!.Value;
            int cy = (int)Math.Floor(lat / cell), cx = Wrap((int)Math.Floor(lon / cell));
            // Cells of longitude narrow towards the poles: look further east and west there.
            var kmPerLonCell = 111.32 * Math.Cos(Math.Min(89.9, Math.Abs(lat) + cell) * Math.PI / 180) * cell;
            var spanX = Math.Min(lonCells / 2, (int)Math.Ceiling(JoinKm / Math.Max(0.01, kmPerLonCell)));
            RadioPlace? found = null;
            double best = JoinKm;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -spanX; dx <= spanX; dx++)
                {
                    if (!grid.TryGetValue((cy + dy, Wrap(cx + dx)), out var near)) continue;
                    foreach (var p in near)
                    {
                        var d = Kilometres(lat, lon, p.Lat, p.Lon);
                        if (d <= best) { best = d; found = p; }
                    }
                }
            if (found == null)
            {
                found = new RadioPlace { Lat = lat, Lon = lon, CountryCode = (s.CountryCode ?? "").ToUpperInvariant(), Country = (s.Country ?? "").Trim() };
                places.Add(found);
                if (!grid.TryGetValue((cy, cx), out var list)) grid[(cy, cx)] = list = new();
                list.Add(found);
            }
            found.Stations.Add(s);
        }
        foreach (var p in places)
        {
            var region = p.Stations.Select(s => (s.State ?? "").Trim()).Where(n => n.Length > 1)
                .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).Select(g => g.First()).FirstOrDefault();
            p.Name = region ?? (p.Country.Length > 0 ? p.Country : "Radio");
        }
        return places;

        static int Wrap(int x) => ((x % lonCells) + lonCells) % lonCells; // the date line joins both sides
    }

    /// <summary>Great-circle distance (haversine), in kilometres.</summary>
    public static double Kilometres(double lat1, double lon1, double lat2, double lon2)
    {
        const double r = 6371, rad = Math.PI / 180;
        var dLat = (lat2 - lat1) * rad;
        var dLon = (lon2 - lon1) * rad;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * rad) * Math.Cos(lat2 * rad) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * r * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>
    /// Where to turn the globe for a country: the median position of its stations (a median, so
    /// overseas territories do not drag the view into the ocean). Null when it has none.
    /// </summary>
    public static (double Lat, double Lon)? CenterOf(IEnumerable<RadioPlace> places, string countryCode)
    {
        var mine = places.Where(p => string.Equals(p.CountryCode, countryCode, StringComparison.OrdinalIgnoreCase)).ToList();
        if (mine.Count == 0) return null;
        static double Median(List<double> v) { v.Sort(); return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2; }
        return (Median(mine.Select(p => p.Lat).ToList()), Median(mine.Select(p => p.Lon).ToList()));
    }

    /// <summary>Where to turn the globe, and how close, to see a whole country (its farthest tenth left out: overseas territories).</summary>
    public static (double Lat, double Lon, double Zoom)? FrameOf(IReadOnlyList<RadioPlace> places, string countryCode)
    {
        if (CenterOf(places, countryCode) is not { } c) return null;
        var km = places.Where(p => string.Equals(p.CountryCode, countryCode, StringComparison.OrdinalIgnoreCase))
            .Select(p => Kilometres(c.Lat, c.Lon, p.Lat, p.Lon)).Order().ToList();
        var angle = Math.Min(Math.PI / 2, km[(km.Count - 1) * 9 / 10] / 6371);
        return (c.Lat, c.Lon, Math.Clamp(0.9 / Math.Max(0.01, Math.Sin(angle)), 1, 8));
    }
}

/// <summary>Something found on the globe: a country (no place), a place (no station) or a station.</summary>
public sealed record GlobeHit(string Title, string CountryCode, string Country, int Count, RadioPlace? Place = null, RadioStation? Station = null)
{
    /// <summary>
    /// Countries, then places, then stations whose name contains the words (accents and case ignored), those that
    /// start with them first, then the biggest. Works on the stations already loaded: nothing is sent.
    /// </summary>
    public static List<GlobeHit> Search(IReadOnlyList<RadioPlace> places, string query, Func<string, string, string> countryName)
    {
        query = query.Trim();
        if (query.Length < 2) return new();
        var compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
        int At(string? s) => string.IsNullOrEmpty(s) ? -1
            : compare.IndexOf(s.Trim(), query, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace);

        var countries = places.Where(p => p.CountryCode.Length == 2).GroupBy(p => p.CountryCode)
            .Select(g => (Code: g.Key, Name: countryName(g.Key, g.First().Country), Count: g.Sum(p => p.Stations.Count)))
            .ToDictionary(c => c.Code);
        string NameOf(RadioPlace p) => countries.TryGetValue(p.CountryCode, out var c) ? c.Name : p.Country;

        var hits = countries.Values.Select(c => (At: At(c.Name), c)).Where(x => x.At >= 0)
            .OrderBy(x => x.At > 0).ThenByDescending(x => x.c.Count).Take(2)
            .Select(x => new GlobeHit(x.c.Name, x.c.Code, x.c.Name, x.c.Count)).ToList();
        hits.AddRange(places.Where(p => p.Name != p.Country).Select(p => (At: At(p.Name), p)).Where(x => x.At >= 0)
            .OrderBy(x => x.At > 0).ThenByDescending(x => x.p.Stations.Count)
            .DistinctBy(x => (x.p.Name.ToLowerInvariant(), x.p.CountryCode)).Take(3)
            .Select(x => new GlobeHit(x.p.Name, x.p.CountryCode, NameOf(x.p), x.p.Stations.Count, x.p)));
        hits.AddRange(places.SelectMany(p => p.Stations.Select(s => (At: At(s.Name), p, s))).Where(x => x.At >= 0)
            .OrderBy(x => x.At > 0).ThenByDescending(x => x.s.ClickCount).Take(8 - hits.Count)
            .Select(x => new GlobeHit(x.s.Name.Trim(), x.p.CountryCode, NameOf(x.p), 1, x.p, x.s)));
        return hits;
    }
}

/// <summary>
/// Orthographic projection of the globe (the Earth seen from far away), turned so that
/// (<see cref="Lat"/>, <see cref="Lon"/>) faces the viewer. Screen units: the globe is a disc of
/// radius 1 around (0, 0), x to the right, y up.
/// </summary>
public readonly struct GlobeView
{
    public double Lat { get; }
    public double Lon { get; }
    private readonly double _sinLat, _cosLat, _sinLon, _cosLon;

    /// <summary>Latitudes are kept within ±85° so the poles never turn the globe upside down.</summary>
    public const double MaxLat = 85;

    public GlobeView(double lat, double lon)
    {
        Lat = Math.Clamp(lat, -MaxLat, MaxLat);
        Lon = NormalizeLon(lon);
        const double rad = Math.PI / 180;
        _sinLat = Math.Sin(Lat * rad); _cosLat = Math.Cos(Lat * rad);
        _sinLon = Math.Sin(Lon * rad); _cosLon = Math.Cos(Lon * rad);
    }

    public static double NormalizeLon(double lon)
    {
        lon %= 360;
        if (lon > 180) lon -= 360;
        else if (lon <= -180) lon += 360;
        return lon;
    }

    /// <summary>Unit vector of a position (precomputed once for the map's points).</summary>
    public static (double A, double B, double Z) Vector(double lat, double lon)
    {
        const double rad = Math.PI / 180;
        var c = Math.Cos(lat * rad);
        return (c * Math.Cos(lon * rad), c * Math.Sin(lon * rad), Math.Sin(lat * rad));
    }

    /// <summary>Projects a unit vector. Returns false when the point is on the far side.</summary>
    public bool Project(double a, double b, double z, out double x, out double y)
    {
        var u = a * _cosLon + b * _sinLon;
        x = b * _cosLon - a * _sinLon;
        y = _cosLat * z - _sinLat * u;
        return _sinLat * z + _cosLat * u >= 0;
    }

    public bool Project(double lat, double lon, out double x, out double y)
    {
        var (a, b, z) = Vector(lat, lon);
        return Project(a, b, z, out x, out y);
    }

    /// <summary>The position under a screen point, or null outside the disc.</summary>
    public (double Lat, double Lon)? Unproject(double x, double y)
    {
        var r2 = x * x + y * y;
        if (r2 > 1) return null;
        var c = Math.Sqrt(1 - r2); // depth towards the viewer
        // Inverse of Project: rebuild the vector in the turned frame, then turn it back.
        var u = c * _cosLat - y * _sinLat;
        var z = c * _sinLat + y * _cosLat;
        var a = u * _cosLon - x * _sinLon;
        var b = u * _sinLon + x * _cosLon;
        const double deg = 180 / Math.PI;
        return (Math.Asin(Math.Clamp(z, -1, 1)) * deg, Math.Atan2(b, a) * deg);
    }
}

/// <summary>
/// Outlines of the countries for the globe: Natural Earth 1:50m (public domain, via the
/// world-atlas package), simplified and stored as "world-map.bin" (gzip; "SHZG", version,
/// ring count, then per ring its point count and longitude/latitude pairs in hundredths of a
/// degree as 16-bit integers). Rings are kept as unit vectors, ready to project.
/// </summary>
public sealed class GlobeMap
{
    public IReadOnlyList<double[]> Rings { get; }

    private GlobeMap(List<double[]> rings) => Rings = rings;

    private static readonly Lazy<GlobeMap> Embedded = new(() =>
    {
        using var s = typeof(GlobeMap).Assembly.GetManifestResourceStream("Shazim.Core.Radio.world-map.bin")
                      ?? throw new InvalidOperationException("world-map.bin missing");
        return Read(s);
    });

    /// <summary>The map built into the app.</summary>
    public static GlobeMap World => Embedded.Value;

    /// <summary>Total points of all rings (for tests).</summary>
    public int PointCount => Rings.Sum(r => r.Length / 3);

    public static GlobeMap Read(Stream compressed)
    {
        using var gz = new GZipStream(compressed, CompressionMode.Decompress);
        using var r = new BinaryReader(gz);
        if (new string(r.ReadChars(4)) != "SHZG") throw new InvalidDataException("not a globe map");
        if (r.ReadInt32() != 1) throw new InvalidDataException("unknown globe map version");
        var count = r.ReadInt32();
        if (count is < 0 or > 100_000) throw new InvalidDataException("bad ring count");
        var rings = new List<double[]>(count);
        for (int i = 0; i < count; i++)
        {
            var n = r.ReadInt32();
            if (n is < 0 or > 1_000_000) throw new InvalidDataException("bad ring size");
            var ring = new double[n * 3];
            for (int k = 0; k < n; k++)
            {
                double lon = r.ReadInt16() / 100.0, lat = r.ReadInt16() / 100.0;
                var (a, b, z) = GlobeView.Vector(lat, lon);
                ring[k * 3] = a; ring[k * 3 + 1] = b; ring[k * 3 + 2] = z;
            }
            rings.Add(ring);
        }
        return new GlobeMap(rings);
    }
}
