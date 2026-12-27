using System.Text.Json;
using Shazim.Core.Models;
using Shazim.Core.Services;
using Shazim.Core.Video;

namespace Shazim.Core.Catalog;

/// <summary>Searches several catalogues at once: artists (Deezer), songs (Apple and Deezer), and YouTube Music for what neither has.</summary>
public sealed class MusicSearch(CatalogSearchService apple, DeezerCatalogService deezer, YouTubeVideoService videos)
{
    public sealed record Found(List<CatalogArtist> Artists, List<Track> Songs);

    /// <summary>Throws <see cref="HttpRequestException"/> when no catalogue at all can be reached.</summary>
    public async Task<Found> SearchAsync(string query, CancellationToken ct = default)
    {
        query = query.Trim();
        if (query.Length < 2) return new(new(), new());
        var artists = Try(deezer.SearchArtistsAsync(query, 6, ct), ct);
        var songs = Try(apple.SearchAsync(query, ct), ct);
        var more = Try(deezer.SearchTracksAsync(query, ct), ct);
        await Task.WhenAll(artists, songs, more).ConfigureAwait(false);
        if (artists.Result == null && songs.Result == null && more.Result == null) throw new HttpRequestException("No catalogue reached");
        var found = Merge(query, songs.Result ?? new(), more.Result ?? new());
        // A rare song: the largest catalogue of all, asked only then.
        if (found.Count(t => HasAll(query, t)) < 3 && await Try(videos.Music.TracksAsync(query, ct), ct).ConfigureAwait(false) is { } rare) found = Merge(query, found, rare);
        return new(artists.Result ?? new(), found);
    }

    private static async Task<List<T>?> Try<T>(Task<List<T>> search, CancellationToken ct)
    {
        try { return await search.ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Each song once, those that contain all the words typed first; else in the order of the catalogues.</summary>
    public static List<Track> Merge(string query, List<Track> first, List<Track> more) =>
        first.Concat(more).GroupBy(Key).Select(g => g.First()).OrderBy(t => HasAll(query, t) ? 0 : 1).ToList();

    private static bool HasAll(string query, Track t)
    {
        var all = DeezerCatalogService.Fold(t.Artist + t.Title + t.Album);
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => all.Contains(DeezerCatalogService.Fold(w)));
    }

    public static string Key(Track t) =>
        DeezerCatalogService.Fold(TrackExtrasService.MainArtist(t.Artist)) + "\u0001" + DeezerCatalogService.Fold(TrackExtrasService.CleanTitle(t.Title));
}

/// <summary>"In the same style": songs of close artists, the lesser known ones included.</summary>
public sealed class SimilarSongs(DeezerCatalogService deezer)
{
    /// <summary>Songs to play after <paramref name="seed"/>, one or two per artist, none in <paramref name="known"/> (<see cref="MusicSearch.Key"/>).</summary>
    public async Task<List<Track>> AfterAsync(Track seed, IReadOnlySet<string> known, int count = 10, CancellationToken ct = default)
    {
        if (await deezer.FindArtistAsync(seed.Artist, ct).ConfigureAwait(false) is not { } artist) return new();
        var related = await deezer.RelatedAsync(artist.Id, 20, ct).ConfigureAwait(false);
        // Half from the closest, half from the least known of them.
        var picked = related.Take(4).Concat(related.Skip(4).OrderBy(a => a.Fans).Take(4)).Prepend(artist).ToList();
        var tops = await Task.WhenAll(picked.Select(async a =>
        {
            try { return await deezer.TopTracksAsync(a.Id, 10, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return new List<Track>(); }
        })).ConfigureAwait(false);
        return tops.SelectMany(l => l.Where(t => !known.Contains(MusicSearch.Key(t))).OrderBy(_ => Random.Shared.Next()).Take(2))
            .GroupBy(MusicSearch.Key).Select(g => g.First()).OrderBy(_ => Random.Shared.Next()).Take(count).ToList();
    }
}
