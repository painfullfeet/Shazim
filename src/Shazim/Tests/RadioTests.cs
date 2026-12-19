using System.Net;
using System.Text.Json;
using Shazim.Core.Radio;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class RadioStationTests
{
    [Fact]
    public void Deserialize_MapsRadioBrowserFields()
    {
        var list = JsonSerializer.Deserialize<List<RadioStation>>("""
        [{"stationuuid":"abc","name":"FIP","url_resolved":"https://icecast.radiofrance.fr/fip-hifi.aac",
          "favicon":"https://x.fr/fip.png","country":"France","countrycode":"FR","tags":"jazz,eclectic",
          "codec":"AAC","bitrate":192,"hls":0,"lastcheckok":1,"clickcount":4200}]
        """)!;
        var s = Assert.Single(list);
        Assert.Equal("abc", s.Id);
        Assert.Equal("FIP", s.Name);
        Assert.Equal("https://icecast.radiofrance.fr/fip-hifi.aac", s.Url);
        Assert.Equal("FR", s.CountryCode);
        Assert.Equal(192, s.Bitrate);
        Assert.Equal(4200, s.ClickCount);
    }

    [Fact]
    public void Deserialize_MissingLastCheckMeansWorking()
    {
        var s = JsonSerializer.Deserialize<List<RadioStation>>("""[{"stationuuid":"a"}]""")![0];
        Assert.Equal(1, s.LastCheckOk);
    }

    [Theory]
    [InlineData("pop,dance,house", 128, "MP3", "Pop · Dance · 128 kbps MP3")]
    [InlineData("a, rock ,averyveryverylongtagname,jazz", 0, "AAC", "Rock · Jazz · AAC")]
    [InlineData("", 96, "", "96 kbps")]
    [InlineData("", 0, "", "")]
    public void Detail_TwoTagsThenQuality(string tags, int bitrate, string codec, string expected)
    {
        var s = new RadioStation { Tags = tags, Bitrate = bitrate, Codec = codec };
        Assert.Equal(expected, s.Detail);
    }

    [Fact]
    public void ToTrack_IsALiveStreamTrack()
    {
        var t = new RadioStation { Id = "uuid", Name = "  Nova  ", Country = "France", Favicon = "https://nova.fr/logo.png" }.ToTrack();
        Assert.Equal(RadioService.TrackPrefix + "uuid", t.Id);
        Assert.Equal("Nova", t.Title);
        Assert.Equal("France", t.Artist);
        Assert.Equal("https://nova.fr/logo.png", t.AlbumArtUrl);
        Assert.Equal("radio", t.Source);
        Assert.True(RadioService.IsRadio(t));
    }

    [Fact]
    public void ToTrack_NoCountryAndInsecureLogo()
    {
        var t = new RadioStation { Id = "u", Name = "X", Favicon = "http://x.fr/logo.png" }.ToTrack();
        Assert.Equal("Radio", t.Artist);
        Assert.Equal("", t.AlbumArtUrl);
    }

    [Fact]
    public void IsRadio_OnlyForRadioIds()
    {
        Assert.False(RadioService.IsRadio(null));
        Assert.False(RadioService.IsRadio(TestDb.Track("yt:abc")));
        Assert.False(RadioService.IsRadio(TestDb.Track("RADIO:abc"))); // case-sensitive prefix
        Assert.True(RadioService.IsRadio(TestDb.Track("radio:abc")));
    }

    [Fact]
    public void Playable_FiltersSchemesPlaylistsAndCodecs()
    {
        var list = RadioService.Playable(new[]
        {
            new RadioStation { Id = "http", Name = "Http", Url = "http://x.fr/live", Codec = "mp3" },
            new RadioStation { Id = "aacplus", Name = "AacPlus", Url = "https://x.fr/live", Codec = "AAC+" },
            new RadioStation { Id = "pls", Name = "Pls", Url = "https://x.fr/list.PLS", Codec = "MP3" },
            new RadioStation { Id = "ftp", Name = "Ftp", Url = "ftp://x.fr/live.mp3", Codec = "MP3" },
            new RadioStation { Id = "rel", Name = "Relative", Url = "/live.mp3", Codec = "MP3" },
            new RadioStation { Id = "m3u8", Name = "M3u8", Url = "https://x.fr/a/INDEX.M3U8", Codec = "AAC" },
        });
        Assert.Equal(new[] { "http", "aacplus" }, list.Select(s => s.Id));
    }

    [Fact]
    public void Playable_OneStationPerNameIgnoringCaseAndSpaces()
    {
        var list = RadioService.Playable(new[]
        {
            new RadioStation { Id = "low", Name = "Radio X ", Url = "https://x.fr/64", Codec = "MP3", Bitrate = 64 },
            new RadioStation { Id = "high", Name = "radio x", Url = "https://x.fr/320", Codec = "MP3", Bitrate = 320 },
            new RadioStation { Id = "other", Name = "Radio Y", Url = "https://y.fr/128", Codec = "AAC", Bitrate = 128 },
        });
        Assert.Equal(new[] { "high", "other" }, list.Select(s => s.Id));
    }
}

public class RadioServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shazim_radio_" + Guid.NewGuid().ToString("N"));
    private string FavoritesFile => Path.Combine(_dir, "radios.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private const string Stations = """
    [{"stationuuid":"1","name":"Good","url_resolved":"https://x.fr/live.mp3","codec":"MP3","bitrate":128},
     {"stationuuid":"2","name":"Hls","url_resolved":"https://x.fr/index.m3u8","codec":"AAC","hls":1}]
    """;

    private RadioService NewService(FakeHandler handler) =>
        new(new FakeHttpFactory(handler), new NullLogger<RadioService>(), FavoritesFile);

    private static RadioStation Station(string id, string name = "Station") =>
        new() { Id = id, Name = name, Url = "https://x.fr/" + id + ".mp3", Codec = "MP3" };

    // ===== Catalogue =====

    [Fact]
    public async Task TopAsync_CountryAsksForThatCountryAndKeepsPlayableOnly()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, Stations));
        var list = await NewService(handler).TopAsync("FR");

        Assert.Equal("1", Assert.Single(list).Id);
        var uri = Assert.Single(handler.Requests).RequestUri!;
        Assert.Equal("/json/stations/search", uri.AbsolutePath);
        Assert.Contains("countrycode=FR", uri.Query);
        Assert.Contains("order=clickcount", uri.Query);
        Assert.Contains("hidebroken=true", uri.Query);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("FRA")]
    public async Task TopAsync_NoValidCountryMeansWorld(string? country)
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, "[]"));
        await NewService(handler).TopAsync(country);
        Assert.DoesNotContain("countrycode", handler.Requests[0].RequestUri!.Query);
    }

    [Fact]
    public async Task SearchAsync_ByNameOrByStyle_Escaped()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, "[]"));
        var service = NewService(handler);
        await service.SearchAsync("  rock & roll ", byTag: false);
        await service.SearchAsync("hip hop", byTag: true);

        Assert.Contains("name=rock%20%26%20roll&", handler.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Contains("tag=hip%20hop&", handler.Requests[1].RequestUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" a ")]
    public async Task SearchAsync_TooShortSendsNothing(string text)
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, Stations));
        Assert.Empty(await NewService(handler).SearchAsync(text, byTag: false));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Requests_CarryANamedUserAgent()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, "[]"));
        await NewService(handler).TopAsync(null);
        Assert.Contains("Shazim", string.Join(" ", handler.Requests[0].Headers.GetValues("User-Agent")));
    }

    [Fact]
    public async Task Server_DownFallsBackToTheNextAndRemembersIt()
    {
        var handler = new FakeHandler(req => req.RequestUri!.Host.StartsWith("de1.")
            ? (HttpStatusCode.ServiceUnavailable, "")
            : (HttpStatusCode.OK, Stations));
        var service = NewService(handler);

        Assert.Single(await service.TopAsync("FR"));
        Assert.Equal(new[] { "de1.api.radio-browser.info", "de2.api.radio-browser.info" }, handler.Requests.Select(r => r.RequestUri!.Host));

        handler.Requests.Clear();
        await service.TopAsync("FR");
        Assert.Equal("de2.api.radio-browser.info", Assert.Single(handler.Requests).RequestUri!.Host);
    }

    [Fact]
    public async Task Server_AllDownThrowsHttpRequestException()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.InternalServerError, ""));
        await Assert.ThrowsAsync<HttpRequestException>(() => NewService(handler).TopAsync("FR"));
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Answer_NotJsonThrowsJsonException()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, "<html>maintenance</html>"));
        await Assert.ThrowsAnyAsync<JsonException>(() => NewService(handler).TopAsync("FR"));
    }

    [Fact]
    public async Task ReportClick_CallsTheClickUrlAndNeverThrows()
    {
        var ok = new FakeHandler(_ => (HttpStatusCode.OK, "{}"));
        await NewService(ok).ReportClickAsync(Station("a b"));
        Assert.Equal("/json/url/a%20b", Assert.Single(ok.Requests).RequestUri!.AbsolutePath);

        var down = new FakeHandler(_ => (HttpStatusCode.InternalServerError, ""));
        await NewService(down).ReportClickAsync(Station("x")); // swallowed
        Assert.Equal(3, down.Requests.Count);
    }

    // ===== Favourites =====

    [Fact]
    public void Favorites_EmptyWhenNoFile()
    {
        var service = NewService(new FakeHandler(_ => (HttpStatusCode.OK, "[]")));
        Assert.Empty(service.Favorites());
        Assert.False(service.IsFavorite("1"));
    }

    [Fact]
    public void SetFavorite_NewestFirstNoDuplicatesAndSaved()
    {
        var service = NewService(new FakeHandler(_ => (HttpStatusCode.OK, "[]")));
        int changed = 0;
        service.FavoritesChanged += (_, _) => changed++;

        service.SetFavorite(Station("1", "One"), true);
        service.SetFavorite(Station("2", "Two"), true);
        service.SetFavorite(Station("1", "One renamed"), true);

        Assert.Equal(new[] { "1", "2" }, service.Favorites().Select(s => s.Id));
        Assert.Equal("One renamed", service.Favorites()[0].Name);
        Assert.Equal(3, changed);
        Assert.True(File.Exists(FavoritesFile));
        Assert.False(File.Exists(FavoritesFile + ".tmp"));

        var reloaded = NewService(new FakeHandler(_ => (HttpStatusCode.OK, "[]")));
        Assert.Equal(new[] { "1", "2" }, reloaded.Favorites().Select(s => s.Id));
        Assert.True(reloaded.IsFavorite("2"));
    }

    [Fact]
    public void SetFavorite_FalseRemoves()
    {
        var service = NewService(new FakeHandler(_ => (HttpStatusCode.OK, "[]")));
        service.SetFavorite(Station("1"), true);
        service.SetFavorite(Station("1"), false);
        Assert.False(service.IsFavorite("1"));
        Assert.Empty(NewService(new FakeHandler(_ => (HttpStatusCode.OK, "[]"))).Favorites());
    }

    [Fact]
    public void Favorites_CorruptFileStartsEmpty()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FavoritesFile, "{ not json");
        var service = NewService(new FakeHandler(_ => (HttpStatusCode.OK, "[]")));
        Assert.Empty(service.Favorites());
        service.SetFavorite(Station("1"), true); // and can be written again
        Assert.Single(NewService(new FakeHandler(_ => (HttpStatusCode.OK, "[]"))).Favorites());
    }

    [Fact]
    public void Favorites_ReturnsACopy()
    {
        var service = NewService(new FakeHandler(_ => (HttpStatusCode.OK, "[]")));
        service.SetFavorite(Station("1"), true);
        var snapshot = service.Favorites();
        service.SetFavorite(Station("2"), true);
        Assert.Single(snapshot);
    }
}
