using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shazim.App.Infrastructure;
using Shazim.Core.Podcasts;

namespace Shazim.App.Views;

/// <summary>The big player for a podcast episode: whole picture, what it is about, title.</summary>
public partial class ExpandedPlayerView
{
    private const double AboutClosed = 3 * 23; // three lines
    private readonly PodcastService _podcasts;
    private PodcastsView.EpisodeRow? _episode;
    private string _summary = "";
    private bool _aboutOpen;

    private void ShowEpisode(Core.Models.Track track)
    {
        FollowToggle.IsChecked = _player.IsFavorite;
        FollowToggle.ToolTip = Loc.T(_player.IsFavorite ? "podcast.unfollow" : "podcast.follow_tip");
        System.Windows.Automation.AutomationProperties.SetName(FollowToggle, (string)FollowToggle.ToolTip);
        EpisodeNotice.Text = _player.Notice;
        EpisodeNotice.Visibility = string.IsNullOrEmpty(_player.Notice) ? Visibility.Collapsed : Visibility.Visible;
        _lyricsFor = null;
        _lyrics = null; // nothing to follow until the next song
        if (_episode?.Episode.Id == track.Id) { _episode.Refresh(); return; }
        if (_podcasts.Find(track.Id) is not { } state) return;

        _episode = new PodcastsView.EpisodeRow(_podcasts, state.Show, state.Episode, state, naming: false);
        EpisodePanel.DataContext = _episode;
        EpisodeArt.Source = Art("600");
        // From a tiny copy: only its colours are left, not the shapes of its letters.
        StageLight.Background = Backdrop.Background = Art("10") is { } colours ? new ImageBrush(colours) { Stretch = Stretch.UniformToFill } : null;
        _summary = EpisodeText.Summary(state.Episode.Description);
        _aboutOpen = false;
        FillAbout();
        LayAbout(animate: false);
    }

    private ImageSource? Art(string width) =>
        (ImageSource?)new ArtworkConverter().Convert(_episode!.Art, typeof(ImageSource), width, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Closed: the gist in three lines. Open: everything, with its links and its chapters to click.</summary>
    private void FillAbout()
    {
        AboutText.Inlines.Clear();
        AboutScroll.ScrollToTop();
        AboutMore.Content = Loc.T(_aboutOpen ? "podcast.less" : "podcast.more");
        if (!_aboutOpen) { AboutText.Text = _summary; return; }
        foreach (var part in EpisodeText.Parts(_episode!.Episode.Description))
        {
            if (part.Url == null && part.Seconds == null) { AboutText.Inlines.Add(new Run(part.Text)); continue; }
            var link = new Hyperlink(new Run(part.Text)) { TextDecorations = null, ToolTip = part.Url ?? Loc.T("podcast.jump") };
            link.SetResourceReference(TextElement.ForegroundProperty, "SignalBrush");
            link.Click += (_, _) =>
            {
                if (part.Url != null) Shell.Open(part.Url);
                else if (_player.Duration > part.Seconds) _player.Seek(part.Seconds!.Value / _player.Duration);
            };
            AboutText.Inlines.Add(link);
        }
    }

    /// <summary>Gives the text its height; the picture takes what is left, and always keeps enough to be seen.</summary>
    private void LayAbout(bool animate)
    {
        if (_episode == null || EpisodePanel.ActualWidth <= 0) return;
        double text = TextHeight();
        bool more = _aboutOpen || text > AboutClosed || _summary.Length < _episode.Episode.Description.Length;
        AboutScroll.Visibility = _summary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AboutMore.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
        double room = EpisodePanel.ActualHeight - EpisodeFoot.ActualHeight - 210; // the picture, the button, the margins
        double height = _aboutOpen ? Math.Min(text, Math.Max(AboutClosed, room)) : Math.Min(text, AboutClosed);
        // The last line fades when there is more below.
        AboutScroll.OpacityMask = text <= height ? null : new LinearGradientBrush
        {
            EndPoint = new Point(0, 1),
            GradientStops = { new GradientStop(Colors.Black, 1 - 30 / height), new GradientStop(Color.FromArgb(0x30, 0, 0, 0), 1) },
        };
        double from = AboutScroll.ActualHeight;
        AboutScroll.BeginAnimation(HeightProperty, null);
        AboutScroll.Height = height;
        if (animate && !Shell.ReduceMotion)
            AboutScroll.BeginAnimation(HeightProperty, new DoubleAnimation(from, height, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop,
            });
    }

    private double TextHeight()
    {
        AboutText.Measure(new Size(EpisodePanel.ActualWidth, double.PositiveInfinity));
        return AboutText.DesiredSize.Height;
    }

    private void EpisodePanel_SizeChanged(object sender, SizeChangedEventArgs e) => LayAbout(animate: false);

    /// <summary>Rounds the corners of the picture and of its stage, whatever their size (radius in Tag).</summary>
    private void Rounded_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        double radius = double.Parse((string)element.Tag, System.Globalization.CultureInfo.InvariantCulture);
        element.Clip = new RectangleGeometry(new Rect(e.NewSize), radius, radius);
    }

    internal void ToggleAbout()
    {
        if (_episode == null) return;
        _aboutOpen = !_aboutOpen;
        FillAbout();
        LayAbout(animate: true);
    }

    private void AboutMore_Click(object sender, RoutedEventArgs e) => ToggleAbout();

    private void Show_Click(object sender, RoutedEventArgs e) { if (_episode != null) (Window.GetWindow(this) as MainWindow)?.ShowPodcast(_episode.Show); }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_episode is not { } row || await PodcastsView.ToggleDownloadAsync(_podcasts, row) is not { } error) return;
        if (Window.GetWindow(this) is { } w) MessageBox.Show(w, Loc.T(error), Loc.T("mainwin.podcasts"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
