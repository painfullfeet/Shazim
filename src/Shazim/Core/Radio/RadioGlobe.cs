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

/// <summary>A dot of the map: the stations of one town (stations a few kilometres apart).</summary>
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
    /// The middle of a country: the median position of its stations (a median, so
    /// overseas territories do not drag the view into the ocean). Null when it has none.
    /// </summary>
    public static (double Lat, double Lon)? CenterOf(IEnumerable<RadioPlace> places, string countryCode)
    {
        var mine = places.Where(p => string.Equals(p.CountryCode, countryCode, StringComparison.OrdinalIgnoreCase)).ToList();
        if (mine.Count == 0) return null;
        static double Median(List<double> v) { v.Sort(); return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2; }
        return (Median(mine.Select(p => p.Lat).ToList()), Median(mine.Select(p => p.Lon).ToList()));
    }

    /// <summary>
    /// The area to show for a whole country (its farthest tenth left out: overseas territories), as west, south,
    /// east, north. Across the date line, east or west goes past 180. Null when the country has no place.
    /// </summary>
    public static (double West, double South, double East, double North)? BoundsOf(IReadOnlyList<RadioPlace> places, string countryCode)
    {
        if (CenterOf(places, countryCode) is not { } c) return null;
        var near = places.Where(p => string.Equals(p.CountryCode, countryCode, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => Kilometres(c.Lat, c.Lon, p.Lat, p.Lon)).ToList();
        near = near.Take((near.Count - 1) * 9 / 10 + 1).ToList();
        var lons = near.Select(p => c.Lon + Math.IEEERemainder(p.Lon - c.Lon, 360)).ToList();
        const double margin = 0.3; // degrees: a country with one place is still an area
        return (lons.Min() - margin, Math.Max(-85, near.Min(p => p.Lat) - margin), lons.Max() + margin, Math.Min(85, near.Max(p => p.Lat) + margin));
    }
}

/// <summary>Something found on the map: a country (no place), a place (no station) or a station.</summary>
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
