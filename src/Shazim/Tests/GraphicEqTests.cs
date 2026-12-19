using Shazim.Core.Audio;
using Xunit;

namespace Shazim.Tests;

public class GraphicEqTests
{
    [Fact]
    public void Flat_sliders_add_no_filter() => Assert.Empty(GraphicEq.Bands(new double[10]));

    [Fact]
    public void Ends_are_shelves_and_the_middle_peaks()
    {
        var bands = GraphicEq.Bands(new double[] { 6, 0, 0, 0, 0, -3, 0, 0, 0, 4 });
        Assert.Equal(3, bands.Length);
        Assert.Equal(('L', 32f, 0.7f, 6f), bands[0]);
        Assert.Equal(('P', 1000f, 1.4f, -3f), bands[1]);
        Assert.Equal(('H', 16000f, 0.7f, 4f), bands[2]);
    }

    [Fact]
    public void Stored_values_are_cleaned()
    {
        var g = GraphicEq.Normalize(new[] { 40, double.NaN, -99, 1.26 });
        Assert.Equal(new double[] { 12, 0, -12, 1.3, 0, 0, 0, 0, 0, 0 }, g);
        Assert.Equal(10, GraphicEq.Normalize(null).Length);
    }

    [Theory]
    [InlineData(32f, "32")]
    [InlineData(1000f, "1k")]
    [InlineData(16000f, "16k")]
    public void Labels_are_short(float hz, string expected) => Assert.Equal(expected, GraphicEq.Label(hz));
}
