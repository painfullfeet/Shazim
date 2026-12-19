using Shazim.Core.Player;
using Xunit;

namespace Shazim.Tests;

public class DjTransitionTests
{
    [Fact]
    public void Compatible_SameOrDoubleTempo()
    {
        Assert.True(DjTransition.Compatible(124, 126));
        Assert.True(DjTransition.Compatible(128, 64));
        Assert.True(DjTransition.Compatible(85, 170));
        Assert.False(DjTransition.Compatible(124, 100));
        Assert.False(DjTransition.Compatible(0, 120));
    }

    [Fact]
    public void Seconds_RoundsToWholeBars()
    {
        // 120 BPM: one bar = 2 s; 5 s becomes 2 or 3 bars → 4 or 6 s (round to even: 2 bars).
        Assert.Equal(4, DjTransition.Seconds(5, 120, 122), 3);
        Assert.Equal(6, DjTransition.Seconds(6, 120, 120), 3);
        // 128 BPM: bar = 1.875 s; 5 s → 3 bars = 5.625 s.
        Assert.Equal(5.625, DjTransition.Seconds(5, 128, 128), 3);
    }

    [Fact]
    public void Seconds_UnchangedWithoutMatchingTempos()
    {
        Assert.Equal(5, DjTransition.Seconds(5, null, 120));
        Assert.Equal(5, DjTransition.Seconds(5, 120, 95));
    }

    [Fact]
    public void Seconds_NeverAboveTwelve()
    {
        Assert.True(DjTransition.Seconds(12, 60, 60) <= 12);
        Assert.True(DjTransition.Seconds(1, 200, 200) >= 1);
    }
}
