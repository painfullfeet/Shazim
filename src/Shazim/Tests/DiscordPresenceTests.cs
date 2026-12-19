using System.Text.Json;
using Shazim.Core.Social;
using Xunit;

namespace Shazim.Tests;

public class DiscordPresenceTests
{
    [Fact]
    public async Task Frames_round_trip()
    {
        var bytes = DiscordPresence.Encode(1, "{\"a\":\"é\"}");
        Assert.Equal(1, BitConverter.ToInt32(bytes, 0));
        var (op, json) = await DiscordPresence.ReadAsync(new MemoryStream(bytes), CancellationToken.None);
        Assert.Equal(1, op);
        Assert.Equal("{\"a\":\"é\"}", json);
    }

    [Fact]
    public void Activity_is_listening_with_song_time_and_art()
    {
        var start = new DateTime(2026, 12, 19, 22, 0, 0, DateTimeKind.Utc);
        var a = new DiscordActivity("Alors on danse", "Stromae", "Cheese", "https://example.org/a.jpg", start, start.AddMinutes(3));
        using var doc = JsonDocument.Parse(DiscordPresence.Command(a, 42, "n1"));
        var root = doc.RootElement;
        Assert.Equal("SET_ACTIVITY", root.GetProperty("cmd").GetString());
        var act = root.GetProperty("args").GetProperty("activity");
        Assert.Equal(42, root.GetProperty("args").GetProperty("pid").GetInt32());
        Assert.Equal(2, act.GetProperty("type").GetInt32());
        Assert.Equal("Alors on danse", act.GetProperty("details").GetString());
        Assert.Equal("Stromae", act.GetProperty("state").GetString());
        Assert.Equal(180_000, act.GetProperty("timestamps").GetProperty("end").GetInt64() - act.GetProperty("timestamps").GetProperty("start").GetInt64());
        Assert.Equal("https://example.org/a.jpg", act.GetProperty("assets").GetProperty("large_image").GetString());
    }

    [Fact]
    public void Null_activity_clears_and_texts_are_bounded()
    {
        using var clear = JsonDocument.Parse(DiscordPresence.Command(null, 1, "n"));
        Assert.Equal(JsonValueKind.Null, clear.RootElement.GetProperty("args").GetProperty("activity").ValueKind);

        var a = new DiscordActivity(new string('x', 300), "A", "", "http://not-https", null, null);
        using var doc = JsonDocument.Parse(DiscordPresence.Command(a, 1, "n"));
        var act = doc.RootElement.GetProperty("args").GetProperty("activity");
        Assert.Equal(128, act.GetProperty("details").GetString()!.Length);
        Assert.Equal(2, act.GetProperty("state").GetString()!.Length);
        Assert.False(act.TryGetProperty("assets", out _));
        Assert.False(act.TryGetProperty("timestamps", out _));
    }
}
