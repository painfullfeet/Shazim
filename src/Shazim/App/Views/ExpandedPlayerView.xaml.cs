using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Lyrics;
using Shazim.Core.Video;

namespace Shazim.App.Views;

/// <summary>The player in big: video (or artwork), title, "not the right video?" and synced lyrics.</summary>
public partial class ExpandedPlayerView : UserControl
{
    private readonly PlayerService _player;
    private readonly LyricsService _lyricsService;
    private readonly DispatcherTimer _lyricsClock = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private TrackLyrics? _lyrics;
    private string? _lyricsFor;
    private int _currentLine = -1;
    private readonly List<TextBlock> _lines = new();

    public ExpandedPlayerView()
    {
        InitializeComponent();
        var services = App.Current.Services;
        _player = services.GetRequiredService<PlayerService>();
        _lyricsService = services.GetRequiredService<LyricsService>();
        _player.PropertyChanged += OnPlayerChanged;
        _lyricsClock.Tick += (_, _) => FollowLyrics();
        VideoPopup.Opened += (_, _) => { VideoChoice.IsHitTestVisible = false; VideoList.ItemsSource = _player.Candidates; };
        VideoPopup.Closed += (_, _) => VideoChoice.IsHitTestVisible = true;
        IsVisibleChanged += (_, _) => { if (IsVisible) { UpdateAll(); _lyricsClock.Start(); } else _lyricsClock.Stop(); };
        // Lyrics beside the video when there is room (from the default window size up).
        SizeChanged += (_, _) => LyricsColumn.Width = new GridLength(ActualWidth < 760 ? 0 : ActualWidth < 1100 ? 290 : 360);
    }

    /// <summary>Where MainWindow lays the video in this view.</summary>
    public FrameworkElement VideoArea => BigArt;

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsVisible) return;
        if (e.PropertyName is nameof(PlayerService.Position) or nameof(PlayerService.Duration) or nameof(PlayerService.IsLoading)) return;
        if (e.PropertyName == nameof(PlayerService.IsFavorite)) { LikeButton.IsChecked = _player.IsFavorite; return; }
        UpdateAll();
    }

    private void UpdateAll()
    {
        var t = _player.Current;
        if (t == null) return;
        TitleText.Text = t.DisplayTitle;
        MetaText.Text = string.Join("  ·  ", new[] { t.DisplayArtist, t.Album, t.ReleaseYear }.Where(s => !string.IsNullOrWhiteSpace(s)));
        NoticeText.Text = _player.Notice;
        NoticeText.Visibility = string.IsNullOrEmpty(_player.Notice) ? Visibility.Collapsed : Visibility.Visible;
        LikeButton.IsChecked = _player.IsFavorite;
        VideoChoice.Visibility = _player.Candidates.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        var art = t.HasArtwork
            ? (ImageSource?)new ArtworkConverter().Convert(t.AlbumArtUrl, typeof(ImageSource), "600", System.Globalization.CultureInfo.InvariantCulture)
            : null;
        BigArt.Background = art != null ? new ImageBrush(art) { Stretch = Stretch.UniformToFill } : (Brush)FindResource("ArtPlaceholderBrush");
        Backdrop.Background = art != null ? new ImageBrush(art) { Stretch = Stretch.UniformToFill } : null;

        if (_lyricsFor != t.Id) _ = LoadLyricsAsync(t);
    }

    private async Task LoadLyricsAsync(Core.Models.Track track)
    {
        _lyricsFor = track.Id;
        _lyrics = null;
        _currentLine = -1;
        _lines.Clear();
        LyricsPanel.Children.Clear();
        LyricsEmpty.Text = Loc.T("player.lyrics_loading");
        LyricsEmpty.Visibility = Visibility.Visible;

        TrackLyrics? lyrics = null;
        try { lyrics = await _lyricsService.GetAsync(track); } catch (Exception) { }
        if (_lyricsFor != track.Id) return;
        _lyrics = lyrics;

        if (lyrics == null || lyrics.IsEmpty)
        {
            LyricsEmpty.Text = Loc.T(lyrics?.IsInstrumental == true ? "player.instrumental" : "player.no_lyrics");
            return;
        }
        LyricsEmpty.Visibility = Visibility.Collapsed;
        foreach (var line in lyrics.Lines)
        {
            var tb = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(line.Text) ? "♪" : line.Text,
                TextWrapping = TextWrapping.Wrap, FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14),
                Opacity = lyrics.IsSynced ? 0.38 : 0.85,
                Cursor = lyrics.IsSynced ? Cursors.Hand : null,
                Tag = line.Time
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "PaperBrush");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
            if (lyrics.IsSynced) tb.MouseLeftButtonUp += (_, _) => { if (_player.IsVideo && tb.Tag is TimeSpan ts && _player.Duration > 0) _player.Seek(ts.TotalSeconds / _player.Duration); };
            _lines.Add(tb);
            LyricsPanel.Children.Add(tb);
        }
    }

    /// <summary>Lights up the line being sung (only for full songs: a preview's clock is not the song's).</summary>
    private void FollowLyrics()
    {
        if (_lyrics is not { IsSynced: true } || !_player.IsVideo || _lines.Count == 0) return;
        int index = _lyrics.IndexAt(TimeSpan.FromSeconds(_player.Position + 0.2));
        if (index == _currentLine) return;
        _currentLine = index;
        for (int i = 0; i < _lines.Count; i++)
        {
            double target = i == index ? 1 : Math.Abs(i - index) == 1 ? 0.55 : 0.32;
            if (Shell.ReduceMotion) _lines[i].Opacity = target;
            else _lines[i].BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(220)));
        }
        if (index >= 0 && index < _lines.Count)
        {
            var line = _lines[index];
            var y = line.TransformToAncestor(LyricsPanel).Transform(new Point(0, 0)).Y;
            LyricsScroll.ScrollToVerticalOffset(Math.Max(0, y - LyricsScroll.ActualHeight * 0.35));
        }
    }

    private async void Like_Click(object sender, RoutedEventArgs e)
    {
        await _player.ToggleFavoriteAsync();
        LikeButton.IsChecked = _player.IsFavorite;
        if (_player.IsFavorite && !Shell.ReduceMotion) PlayerBar.Pop(LikeButton);
    }

    private void Collapse_Click(object sender, RoutedEventArgs e) => _player.IsExpanded = false;

    private void VideoList_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(VideoList, d) is ListBoxItem { DataContext: VideoCandidate v })
        {
            VideoPopup.IsOpen = false;
            _player.ChooseVideo(v);
        }
    }

    private void VideoChoice_Click(object sender, RoutedEventArgs e) => VideoPopup.IsOpen = !VideoPopup.IsOpen;
}
