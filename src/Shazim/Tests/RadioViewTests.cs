using System.ComponentModel;
using Shazim.App.Views;
using Shazim.Core.Radio;
using Xunit;

namespace Shazim.Tests;

/// <summary>Rows of the Radio page: what each station shows and when the list refreshes.</summary>
public class RadioViewRowTests
{
    [Fact]
    public void Row_ShowsTrimmedNameCountryAndDetail()
    {
        var row = new RadioView.Row(new RadioStation { Name = " FIP ", Country = "France", Tags = "jazz", Codec = "AAC", Bitrate = 192 }, fav: true);
        Assert.Equal("FIP", row.Name);
        Assert.Equal("France · Jazz · 192 kbps AAC", row.Detail);
        Assert.True(row.IsFavorite);
        Assert.False(row.IsCurrent);
    }

    [Fact]
    public void Row_NoCountryNoDetail()
    {
        Assert.Equal("", new RadioView.Row(new RadioStation(), fav: false).Detail);
        Assert.Equal("Belgique", new RadioView.Row(new RadioStation { Country = "Belgique" }, fav: false).Detail);
    }

    [Theory]
    [InlineData("https://x.fr/logo.png", "https://x.fr/logo.png")]
    [InlineData("HTTPS://x.fr/logo.png", "HTTPS://x.fr/logo.png")]
    [InlineData("http://x.fr/logo.png", "")]
    [InlineData("", "")]
    public void Row_LogoOnlyOverHttps(string favicon, string expected) =>
        Assert.Equal(expected, new RadioView.Row(new RadioStation { Favicon = favicon }, fav: false).Logo);

    [Fact]
    public void Row_NotifiesOnlyRealChanges()
    {
        var row = new RadioView.Row(new RadioStation(), fav: false);
        var changed = new List<string?>();
        ((INotifyPropertyChanged)row).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        row.IsFavorite = false; // same value
        row.IsFavorite = true;
        row.IsCurrent = true;
        row.IsPlaying = true;
        row.IsPlaying = true;

        Assert.Equal(new[] { "IsFavorite", "IsCurrent", "IsPlaying" }, changed);
    }
}
