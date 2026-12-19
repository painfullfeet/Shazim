using Shazim.Core.Models;
using Shazim.Core.Player;
using Xunit;

namespace Shazim.Tests;

public class PlayerSessionTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "shazim-session-" + Guid.NewGuid().ToString("N"), "player-session.json");
    private static readonly DateTime Now = new(2026, 12, 19, 23, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_file)!, recursive: true); } catch (IOException) { }
    }

    private static Track T(string id) => new() { Id = id, Title = "Titre " + id, Artist = "Artiste" };

    [Fact]
    public void Song_queue_and_position_survive_a_restart()
    {
        PlayerSession.Save(PlayerSession.From(T("a"), new[] { T("b"), T("c") }, 83.5, Now), _file);
        var s = PlayerSession.Load(_file, Now.AddHours(10), TimeSpan.FromDays(7))!;
        Assert.Equal(new[] { "a", "b", "c" }, s.Tracks.Select(t => t.Id));
        Assert.Equal("a", s.Current!.Id);
        Assert.Equal(83.5, s.PositionSeconds);
    }

    [Fact]
    public void Nothing_playing_removes_the_session()
    {
        PlayerSession.Save(PlayerSession.From(T("a"), Array.Empty<Track>(), 1, Now), _file);
        PlayerSession.Save(PlayerSession.From(null, Array.Empty<Track>(), 0, Now), _file);
        Assert.Null(PlayerSession.Load(_file, Now, TimeSpan.FromDays(7)));
    }

    [Fact]
    public void Old_or_broken_sessions_are_ignored()
    {
        PlayerSession.Save(PlayerSession.From(T("a"), Array.Empty<Track>(), 1, Now), _file);
        Assert.Null(PlayerSession.Load(_file, Now.AddDays(8), TimeSpan.FromDays(7)));
        File.WriteAllText(_file, "{ broken");
        Assert.Null(PlayerSession.Load(_file, Now, TimeSpan.FromDays(7)));
    }

    [Fact]
    public void Long_queues_are_cut()
    {
        var many = Enumerable.Range(0, 500).Select(i => T(i.ToString()));
        var s = PlayerSession.From(T("x"), many, 0, Now)!;
        Assert.Equal(PlayerSession.MaxUpcoming + 1, s.Tracks.Count);
    }
}
