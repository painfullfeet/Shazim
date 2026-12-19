using Shazim.Core.Player;
using Xunit;

namespace Shazim.Tests;

public class SleepTimerTests
{
    private static readonly DateTime T0 = new(2026, 12, 19, 23, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Minutes_count_down_fade_and_fall_due()
    {
        var t = new SleepTimer();
        t.StartMinutes(30, T0);
        Assert.True(t.IsActive);
        Assert.Equal(TimeSpan.FromMinutes(30), t.Remaining(T0));
        Assert.Equal(1, t.VolumeAt(T0.AddMinutes(29)));
        Assert.Equal(0.5, t.VolumeAt(T0.AddMinutes(30).AddSeconds(-5)), 3);
        Assert.False(t.IsDue(T0.AddMinutes(30).AddSeconds(-1)));
        Assert.True(t.IsDue(T0.AddMinutes(30)));
        Assert.Equal(TimeSpan.Zero, t.Remaining(T0.AddHours(1)));
    }

    [Fact]
    public void End_of_track_has_no_countdown_and_cancel_turns_off()
    {
        var t = new SleepTimer();
        t.StartEndOfTrack();
        Assert.True(t.EndOfTrack);
        Assert.Null(t.Remaining(T0));
        Assert.False(t.IsDue(T0.AddDays(1)));
        Assert.Equal(1, t.VolumeAt(T0));
        t.Cancel();
        Assert.False(t.IsActive);
    }

    [Theory]
    [InlineData(65, "1:05")]
    [InlineData(3600 + 120 + 3, "1:02:03")]
    public void Format_is_short(int seconds, string expected) =>
        Assert.Equal(expected, SleepTimer.Format(TimeSpan.FromSeconds(seconds)));
}
