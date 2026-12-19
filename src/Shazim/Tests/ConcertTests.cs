using System.Net;
using Shazim.Core.Catalog;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class ConcertTests
{
    private const string Key = "AbCdEfGhIjKlMnOpQrStUvWx12345678";
    private static readonly DateTime Today = new(2026, 12, 19);

    private const string Events = """
        {"_embedded":{"events":[
          {"name":"Stromae - Multitude Tour","url":"https://www.ticketmaster.fr/fr/manifestation/stromae/idmanif/1",
           "dates":{"start":{"localDate":"2027-03-14","localTime":"20:00:00"}},
           "_embedded":{"venues":[{"name":"Accor Arena","city":{"name":"Paris"},"country":{"countryCode":"FR"}}],"attractions":[{"name":"Stromae"}]}},
          {"name":"Stromae","url":"https://www.ticketmaster.be/event/2",
           "dates":{"start":{"localDate":"2027-02-01"}},
           "_embedded":{"venues":[{"name":"Palais 12","city":{"name":"Bruxelles"},"country":{"countryCode":"BE"}}],"attractions":[{"name":"Stromae"}]}},
          {"name":"Hommage à Stromae","url":"https://www.ticketmaster.fr/3",
           "dates":{"start":{"localDate":"2027-01-10"}},
           "_embedded":{"venues":[{"name":"Le Bar","city":{"name":"Lyon"},"country":{"countryCode":"FR"}}],"attractions":[{"name":"Tribute Band"}]}},
          {"name":"Stromae","url":"http://insecure.example/4",
           "dates":{"start":{"localDate":"2026-06-01"}},
           "_embedded":{"venues":[{"name":"Old","city":{"name":"Paris"},"country":{"countryCode":"FR"}}],"attractions":[{"name":"Stromae"}]}},
          {"name":"Stromae","url":"http://insecure.example/5",
           "dates":{"start":{"localDate":"2027-05-01","localTime":"21:00:00"}},
           "_embedded":{"venues":[{"name":"Le Dôme","city":{"name":"Saint-Étienne"},"country":{"countryCode":"FR"}}],"attractions":[{"name":"Stromae"}]}}
        ]}}
        """;

    [Fact]
    public void Parse_OnlyTheArtistsOwnUpcomingConcerts_SoonestFirst()
    {
        var list = ConcertService.Parse(Events, "Stromae", Today);
        Assert.Equal(new[] { "Bruxelles", "Paris", "Saint-Étienne" }, list.Select(c => c.City));
        Assert.False(list[0].HasTime);
        Assert.Equal(new DateTime(2027, 3, 14, 20, 0, 0), list[1].Date);
        Assert.Equal("FR", list[1].CountryCode);
        Assert.Equal("", list[2].Url); // http refused
    }

    [Theory]
    [InlineData("paris", "FR", true)]
    [InlineData("PARÍS", "", true)]
    [InlineData("Lyon", "FR", false)]
    [InlineData("", "FR", true)]
    [InlineData("", "BE", false)]
    [InlineData("St Etienne", "FR", false)]
    public void IsNear_ComparesCityAndCountry(string city, string country, bool near)
    {
        var paris = new Concert("Stromae", "x", Today, false, "Accor Arena", "Paris", "FR", "");
        Assert.Equal(near, ConcertService.IsNear(paris, city, country));
    }

    [Fact]
    public void IsNear_SaintAndStAreTheSame()
    {
        var c = new Concert("Stromae", "x", Today, false, "Le Dôme", "Saint-Étienne", "FR", "");
        Assert.True(ConcertService.IsNear(c, "St Etienne", "FR"));
    }

    private static (ConcertService, FakeHandler) Make(string key = Key, HttpStatusCode code = HttpStatusCode.OK)
    {
        var handler = new FakeHandler(_ => (code, Events));
        var service = new ConcertService(new FakeHttpFactory(handler), new NullLogger<ConcertService>(), () => key)
        {
            Today = () => Today, Spacing = TimeSpan.Zero
        };
        return (service, handler);
    }

    [Fact]
    public async Task WithoutKey_NothingIsAsked()
    {
        var (service, handler) = Make(key: "");
        Assert.False(service.HasKey);
        Assert.Empty(await service.ForArtistAsync("Stromae"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ForArtist_SendsMainArtistAndCountry_AndKeepsTheAnswer()
    {
        var (service, handler) = Make();
        await service.ForArtistAsync("Stromae feat. Pomme", "fr");
        await service.ForArtistAsync("Stromae", "FR");
        Assert.Single(handler.Requests);
        var q = handler.Requests[0].RequestUri!.Query;
        Assert.Contains("keyword=Stromae&", q);
        Assert.Contains("countryCode=FR", q);
        Assert.DoesNotContain("Pomme", q);
    }

    [Fact]
    public async Task Near_FiltersByCity()
    {
        var (service, _) = Make();
        var near = await service.NearAsync(new[] { "Stromae" }, "Paris", "FR");
        Assert.Equal("Accor Arena", Assert.Single(near).Venue);
    }

    [Fact]
    public async Task RejectedKey_IsReported()
    {
        var (service, _) = Make(code: HttpStatusCode.Unauthorized);
        await Assert.ThrowsAsync<ConcertKeyRejectedException>(() => service.NearAsync(new[] { "Stromae" }, "", "FR"));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("short", false)]
    [InlineData("AbCdEfGhIjKlMnOpQrStUvWx12345678", true)]
    [InlineData("AbCdEfGhIjKlMnOp QrStUvWx", false)]
    public void IsPlausibleKey(string key, bool ok) => Assert.Equal(ok, ConcertService.IsPlausibleKey(key));
}
