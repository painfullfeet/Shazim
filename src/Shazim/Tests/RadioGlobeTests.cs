using System.Net;
using System.Text.Json;
using Shazim.Core.Services;
using Shazim.Core.Radio;
using Xunit;

namespace Shazim.Tests;

/// <summary>The radio globe: stations with a position, places, projection, map, and the country list.</summary>
public class RadioGlobeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shazim_globe_" + Guid.NewGuid().ToString("N"));
    private string FavoritesFile => Path.Combine(_dir, "radios.json");
    private string GlobeFile => Path.Combine(_dir, "radio-globe.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private RadioService NewService(FakeHandler handler) =>
        new(new FakeHttpFactory(handler), new NullLogger<RadioService>(), FavoritesFile);

    private static RadioStation At(string id, double lat, double lon, int clicks = 0, string cc = "FR", string state = "", string name = "") =>
        new() { Id = id, Name = name.Length > 0 ? name : "S" + id, Lat = lat, Lon = lon, ClickCount = clicks, CountryCode = cc, Country = cc == "FR" ? "France" : cc, State = state,
                Url = $"https://x.example/{id}.mp3", Codec = "MP3" };

    private static string Json(IEnumerable<RadioStation> stations) => JsonSerializer.Serialize(stations);

    // ===== Station positions =====

    [Fact]
    public void Deserialize_ReadsPositionAndRegion()
    {
        var s = JsonSerializer.Deserialize<List<RadioStation>>("""
        [{"stationuuid":"a","geo_lat":48.85,"geo_long":2.35,"state":"Île-de-France"},{"stationuuid":"b","geo_lat":null,"geo_long":null}]
        """)!;
        Assert.Equal(48.85, s[0].Lat);
        Assert.Equal(2.35, s[0].Lon);
        Assert.Equal("Île-de-France", s[0].State);
        Assert.True(s[0].HasPosition);
        Assert.Null(s[1].Lat);
        Assert.False(s[1].HasPosition);
    }

    [Theory]
    [InlineData(0.0, 0.0, false)]       // "null island": a missing position
    [InlineData(91.0, 2.0, false)]
    [InlineData(45.0, 181.0, false)]
    [InlineData(double.NaN, 2.0, false)]
    [InlineData(-33.9, 18.4, true)]
    [InlineData(0.0, 32.5, true)]       // on the equator is fine
    public void HasPosition_RejectsMissingAndOutOfRange(double lat, double lon, bool expected) =>
        Assert.Equal(expected, new RadioStation { Lat = lat, Lon = lon }.HasPosition);

    [Fact]
    public void Playable_PerCountryKeepsSameNameInTwoCountries()
    {
        var a = At("1", 48.8, 2.3, cc: "FR", name: "Radio 1");
        var b = At("2", 50.8, 4.3, cc: "BE", name: "Radio 1");
        var c = At("3", 48.9, 2.4, cc: "FR", name: "radio 1 ");
        Assert.Single(RadioService.Playable(new[] { a, b, c }));
        Assert.Equal(new[] { "1", "2" }, RadioService.Playable(new[] { a, b, c }, perCountry: true).Select(s => s.Id));
    }

    // ===== Places =====

    [Fact]
    public void Group_JoinsNearbyStationsUnderTheMostPlayed()
    {
        var places = RadioPlace.Group(new[]
        {
            At("paris-small", 48.86, 2.36, clicks: 5, state: "Paris"),
            At("paris-big", 48.85, 2.35, clicks: 900, state: "Île-de-France"),
            At("paris-other", 48.87, 2.30, clicks: 50, state: "Île-de-France"),
            At("lyon", 45.76, 4.84, clicks: 300, state: "Rhône"),
            At("nowhere", 0, 0, clicks: 9999),
        });

        Assert.Equal(2, places.Count);
        var paris = places[0];
        Assert.Equal(48.85, paris.Lat);
        Assert.Equal(new[] { "paris-big", "paris-other", "paris-small" }, paris.Stations.Select(s => s.Id));
        Assert.Equal("Île-de-France", paris.Name); // the region most of its stations give
        Assert.Equal("FR", paris.CountryCode);
        Assert.Equal("Rhône", places[1].Name);
    }

    [Fact]
    public void Group_StationsAcrossACellBorderStillJoin()
    {
        // 0.25° grid: 47.249 and 47.251 fall in two cells but are 200 m apart.
        var places = RadioPlace.Group(new[] { At("a", 47.249, 1.0, clicks: 2), At("b", 47.251, 1.0, clicks: 1) });
        Assert.Equal(2, Assert.Single(places).Stations.Count);
    }

    [Fact]
    public void Group_FarStationsStaySeparateAndNameFallsBackToCountry()
    {
        var places = RadioPlace.Group(new[] { At("a", 50.0, 10.0, cc: "DE"), At("b", 50.0, 10.5, cc: "DE") }); // ~36 km
        Assert.Equal(2, places.Count);
        Assert.All(places, p => Assert.Equal("DE", p.Name));
    }

    [Fact]
    public void Group_JoinsInTheFarNorthWhereCellsAreNarrow()
    {
        // At 70° N a 0.25° cell of longitude is ~9.5 km wide: cells 92 and 94, ~10 km apart.
        var places = RadioPlace.Group(new[] { At("a", 70.0, 23.24, clicks: 2), At("b", 70.0, 23.51, clicks: 1) });
        Assert.Equal(2, Assert.Single(places).Stations.Count);
    }

    [Fact]
    public void Group_JoinsAcrossTheDateLine()
    {
        var places = RadioPlace.Group(new[] { At("a", -17.0, 179.98, clicks: 2, cc: "FJ"), At("b", -17.0, -179.98, clicks: 1, cc: "FJ") });
        Assert.Equal(2, Assert.Single(places).Stations.Count);
    }

    [Fact]
    public void Group_NullTextFieldsFromTheServiceDoNotCrash()
    {
        var list = JsonSerializer.Deserialize<List<RadioStation>>("""
        [{"stationuuid":"a","name":"A","state":null,"countrycode":null,"country":null,"geo_lat":10,"geo_long":10,
          "url_resolved":"https://x.example/a.mp3","codec":"MP3"}]
        """)!;
        var place = Assert.Single(RadioPlace.Group(RadioService.Playable(list, perCountry: true)));
        Assert.Equal("Radio", place.Name);
        Assert.Equal("", place.CountryCode);
    }

    [Fact]
    public void Kilometres_ParisToLyon()
    {
        var d = RadioPlace.Kilometres(48.8566, 2.3522, 45.7640, 4.8357);
        Assert.InRange(d, 385, 400);
        Assert.Equal(0, RadioPlace.Kilometres(10, 20, 10, 20), 6);
    }

    [Fact]
    public void CenterOf_UsesTheMedianSoOverseasTerritoriesDoNotPull()
    {
        var places = RadioPlace.Group(new[]
        {
            At("paris", 48.85, 2.35), At("lyon", 45.76, 4.84), At("lille", 50.63, 3.06),
            At("reunion", -21.1, 55.5), At("be", 50.85, 4.35, cc: "BE"),
        });
        var (lat, lon) = RadioPlace.CenterOf(places, "fr")!.Value;
        Assert.InRange(lat, 45, 51);
        Assert.InRange(lon, 2, 5);
        Assert.Null(RadioPlace.CenterOf(places, "JP"));
    }

    // ===== Projection =====

    [Fact]
    public void Project_CenterIsMiddleAndFarSideIsHidden()
    {
        var view = new GlobeView(46, 2);
        Assert.True(view.Project(46, 2, out var x, out var y));
        Assert.Equal(0, x, 9);
        Assert.Equal(0, y, 9);
        Assert.False(view.Project(-46, -178, out _, out _)); // the antipode
    }

    [Fact]
    public void Project_EastIsRightNorthIsUp()
    {
        var view = new GlobeView(0, 0);
        Assert.True(view.Project(0, 90, out var x, out var y));
        Assert.Equal(1, x, 9);
        Assert.Equal(0, y, 9);
        Assert.True(view.Project(60, 0, out x, out y));
        Assert.Equal(0, x, 9);
        Assert.Equal(Math.Sin(Math.PI / 3), y, 9);
    }

    [Theory]
    [InlineData(46, 2, 48.85, 2.35)]
    [InlineData(-30, 150, -33.87, 151.21)]
    [InlineData(10, 179, 12, -178)]      // across the date line
    [InlineData(80, 0, 85, 120)]
    public void Unproject_IsTheInverseOfProject(double viewLat, double viewLon, double lat, double lon)
    {
        var view = new GlobeView(viewLat, viewLon);
        Assert.True(view.Project(lat, lon, out var x, out var y));
        var back = view.Unproject(x, y)!.Value;
        Assert.Equal(lat, back.Lat, 6);
        Assert.Equal(lon, back.Lon, 6);
    }

    [Fact]
    public void Unproject_OutsideTheDiscIsNull() => Assert.Null(new GlobeView(0, 0).Unproject(0.8, 0.8));

    [Theory]
    [InlineData(190, -170)]
    [InlineData(-190, 170)]
    [InlineData(540, 180)]
    [InlineData(-180, 180)]
    [InlineData(45, 45)]
    public void NormalizeLon_StaysWithinPlusMinus180(double lon, double expected) =>
        Assert.Equal(expected, GlobeView.NormalizeLon(lon), 9);

    [Fact]
    public void View_LatitudeIsClampedSoThePolesNeverFlip()
    {
        Assert.Equal(GlobeView.MaxLat, new GlobeView(120, 0).Lat);
        Assert.Equal(-GlobeView.MaxLat, new GlobeView(-95, 0).Lat);
    }

    // ===== Map =====

    [Fact]
    public void WorldMap_IsEmbeddedAndOnTheUnitSphere()
    {
        var map = GlobeMap.World;
        Assert.InRange(map.Rings.Count, 300, 5000);
        Assert.InRange(map.PointCount, 10_000, 80_000);
        foreach (var ring in map.Rings.Take(50))
            for (int k = 0; k < ring.Length; k += 3)
                Assert.Equal(1, Math.Sqrt(ring[k] * ring[k] + ring[k + 1] * ring[k + 1] + ring[k + 2] * ring[k + 2]), 6);
    }

    [Fact]
    public void WorldMap_HasLandNearParisAndNotInTheMiddleOfThePacific()
    {
        // Points of the outlines within 300 km.
        static int Near(double lat, double lon) => GlobeMap.World.Rings.Sum(r =>
        {
            int n = 0;
            var (a, b, z) = GlobeView.Vector(lat, lon);
            for (int k = 0; k < r.Length; k += 3)
                if (r[k] * a + r[k + 1] * b + r[k + 2] * z > Math.Cos(300 / 6371.0)) n++;
            return n;
        });
        Assert.True(Near(48.85, 2.35) > 0);
        Assert.Equal(0, Near(-30, -140));
    }

    [Fact]
    public void Read_RejectsSomethingElse()
    {
        using var ms = new MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            gz.Write("NOPE\u0001\0\0\0"u8);
        ms.Position = 0;
        Assert.Throws<InvalidDataException>(() => GlobeMap.Read(ms));
    }

    // ===== Countries =====

    [Fact]
    public void Countries_MergedByCodeMostStationsFirst()
    {
        var merged = RadioCountry.Merge(new[]
        {
            new RadioCountry { Code = "fr", Name = "France", Stations = 900 },
            new RadioCountry { Code = "FR", Name = "The French Republic", Stations = 3 },
            new RadioCountry { Code = "BE", Name = "Belgium", Stations = 400 },
            new RadioCountry { Code = "", Name = "Nowhere", Stations = 50 },
            new RadioCountry { Code = "XX", Name = "Empty", Stations = 0 },
        });
        Assert.Equal(new[] { "FR", "BE" }, merged.Select(c => c.Code));
        Assert.Equal("France", merged[0].Name);
        Assert.Equal(903, merged[0].Stations);
    }

    [Fact]
    public async Task CountriesAsync_AsksTheCountryList()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, """[{"name":"Japan","iso_3166_1":"JP","stationcount":120}]"""));
        var list = await NewService(handler).CountriesAsync();
        Assert.Equal("JP", Assert.Single(list).Code);
        Assert.Equal("/json/countries", Assert.Single(handler.Requests).RequestUri!.AbsolutePath);
    }

    // ===== Globe download and cache =====

    [Fact]
    public async Task GlobeAsync_ReadsPagesUntilAShortOneKeepsPlayableWithPositionAndCaches()
    {
        var full = Enumerable.Range(0, RadioService.GlobePageSize).Select(i => At("p" + i, 10 + i % 50, i % 170, name: "N" + i)).ToList();
        var last = new[]
        {
            At("good", 48.8, 2.3, name: "Good"),
            At("nopos", 0, 0, name: "No position"),
            new RadioStation { Id = "hls", Name = "Hls", Lat = 1, Lon = 1, Url = "https://x.example/a.m3u8", Codec = "AAC", Hls = 1 },
        };
        var progress = new List<int>();
        var handler = new FakeHandler(req => (HttpStatusCode.OK, req.RequestUri!.Query.Contains("offset=0") ? Json(full) : Json(last)));
        var service = NewService(handler);

        var list = await service.GlobeAsync(new SyncProgress(progress.Add));

        Assert.Equal(2, handler.Requests.Count);
        var q = handler.Requests[1].RequestUri!.Query;
        Assert.Contains("has_geo_info=true", q);
        Assert.Contains($"offset={RadioService.GlobePageSize}", q);
        Assert.Contains("order=clickcount", q);
        Assert.Equal(RadioService.GlobePageSize + 1, list.Count);
        Assert.Contains(list, s => s.Id == "good");
        Assert.DoesNotContain(list, s => s.Id is "nopos" or "hls");
        Assert.Equal(new[] { RadioService.GlobePageSize, RadioService.GlobePageSize + 3 }, progress);
        Assert.True(File.Exists(GlobeFile));

        // Asked again: from memory, nothing sent.
        Assert.Same(list, await service.GlobeAsync());
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task GlobeAsync_StopsAfterTheLastPage()
    {
        var full = Json(Enumerable.Range(0, RadioService.GlobePageSize).Select(i => At("p" + i, 10, 10 + i % 100, name: "N" + i)));
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, full));
        await NewService(handler).GlobeAsync();
        Assert.Equal(RadioService.GlobeMaxPages, handler.Requests.Count);
    }

    [Fact]
    public async Task GlobeAsync_RecentCacheIsUsedWithoutAsking()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(GlobeFile, Json(new[] { At("cached", 48.8, 2.3) }));
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, "[]"));
        var list = await NewService(handler).GlobeAsync();
        Assert.Equal("cached", Assert.Single(list).Id);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GlobeAsync_OldCacheIsRefreshed()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(GlobeFile, Json(new[] { At("old", 48.8, 2.3) }));
        File.SetLastWriteTimeUtc(GlobeFile, DateTime.UtcNow - RadioService.GlobeCacheAge - TimeSpan.FromHours(1));
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, Json(new[] { At("new", 50.8, 4.3) })));
        var list = await NewService(handler).GlobeAsync();
        Assert.Equal("new", Assert.Single(list).Id);
        Assert.Contains("\"new\"", File.ReadAllText(GlobeFile));
    }

    [Fact]
    public async Task GlobeAsync_OldCacheIsKeptWhenTheServiceIsDown()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(GlobeFile, Json(new[] { At("old", 48.8, 2.3) }));
        File.SetLastWriteTimeUtc(GlobeFile, DateTime.UtcNow - TimeSpan.FromDays(30));
        var handler = new FakeHandler(_ => (HttpStatusCode.InternalServerError, ""));
        var list = await NewService(handler).GlobeAsync();
        Assert.Equal("old", Assert.Single(list).Id);
    }

    [Fact]
    public async Task GlobeAsync_KeepsPagesAlreadyReceivedWhenALaterOneFails()
    {
        var full = Json(Enumerable.Range(0, RadioService.GlobePageSize).Select(i => At("p" + i, 10, 10 + i % 100, name: "N" + i)));
        var handler = new FakeHandler(req => req.RequestUri!.Query.Contains("offset=0") ? (HttpStatusCode.OK, full) : (HttpStatusCode.InternalServerError, ""));
        var list = await NewService(handler).GlobeAsync();
        Assert.Equal(RadioService.GlobePageSize, list.Count);
        Assert.False(File.Exists(GlobeFile)); // not saved: the next session asks again
    }

    [Fact]
    public async Task GlobeAsync_NoCacheAndServiceDownThrows()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.InternalServerError, ""));
        await Assert.ThrowsAsync<HttpRequestException>(() => NewService(handler).GlobeAsync());
    }

    [Fact]
    public async Task GlobeAsync_CorruptCacheIsIgnored()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(GlobeFile, "{ not json");
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, Json(new[] { At("fresh", 48.8, 2.3) })));
        Assert.Equal("fresh", Assert.Single(await NewService(handler).GlobeAsync()).Id);
    }

    /// <summary>IProgress that reports on the calling thread (Progress&lt;T&gt; posts later).</summary>
    private sealed class SyncProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    // ===== Search, style and framing =====

    private static RadioStation At(string name, string state, string code, double lat, double lon, string tags = "", int clicks = 1) => new()
    {
        Id = name, Name = name, State = state, CountryCode = code, Country = code, Lat = lat, Lon = lon, Tags = tags, ClickCount = clicks,
    };

    private static List<RadioPlace> SomePlaces() => RadioPlace.Group(new[]
    {
        At("Radio Orléans", "Orléans", "FR", 47.9, 1.9, clicks: 5), At("FIP", "Paris", "FR", 48.85, 2.35, clicks: 90),
        At("Nova", "Paris", "FR", 48.86, 2.36, clicks: 50), At("Radio Nova Lisboa", "Lisboa", "PT", 38.7, -9.1, clicks: 99),
    });

    private static string CountryName(string code, string fallback) => code == "FR" ? "France" : code == "PT" ? "Portugal" : fallback;

    [Fact]
    public void Globe_search_finds_countries_places_and_stations()
    {
        var places = SomePlaces();
        var country = Assert.Single(GlobeHit.Search(places, "fran", CountryName));
        Assert.Equal(("France", 3), (country.Title, country.Count));
        Assert.Null(country.Place);

        var orleans = GlobeHit.Search(places, "orleans", CountryName); // no accent typed
        Assert.Equal(new[] { "Orléans", "Radio Orléans" }, orleans.Select(h => h.Title));
        Assert.Null(orleans[0].Station);
        Assert.Equal("Radio Orléans", orleans[1].Station!.Name);

        // A name that starts with the words comes before a more played one that only contains them.
        Assert.Equal(new[] { "Nova", "Radio Nova Lisboa" }, GlobeHit.Search(places, "nova", CountryName).Select(h => h.Title));
        Assert.Empty(GlobeHit.Search(places, "n", CountryName));
    }

    [Theory]
    [InlineData("Hip-Hop,rap", "hiphop", true)]
    [InlineData("hip hop", "hiphop", true)]
    [InlineData("Smooth Jazz", "jazz", true)]
    [InlineData("rock", "jazz", false)]
    public void Style_reads_the_tags_however_they_are_written(string tags, string style, bool expected) =>
        Assert.Equal(expected, new RadioStation { Tags = tags }.HasStyle(style));

    [Fact]
    public void Framing_a_country_goes_closer_for_a_small_one()
    {
        var places = RadioPlace.Group(new[]
        {
            At("a", "", "US", 40, -74), At("b", "", "US", 34, -118), At("c", "", "US", 39, -95),
            At("d", "", "BE", 50.8, 4.3), At("e", "", "BE", 51.2, 3.2), At("f", "", "BE", 50.4, 5.6),
        });
        var us = RadioPlace.FrameOf(places, "US")!.Value;
        var be = RadioPlace.FrameOf(places, "BE")!.Value;
        Assert.InRange(us.Zoom, 1, 4);
        Assert.True(be.Zoom > us.Zoom);
        Assert.Null(RadioPlace.FrameOf(places, "FR"));
    }
}
