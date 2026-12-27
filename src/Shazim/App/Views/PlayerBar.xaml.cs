using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Models;
using Shazim.Core.Player;

namespace Shazim.App.Views;

/// <summary>The player bar at the bottom of the window, on every page.</summary>
public partial class PlayerBar : UserControl
{
    private readonly PlayerService _player;
    private readonly SleepTimerService _sleep;
    private bool _dragging;
    private bool _pulsing;

    public PlayerBar()
    {
        InitializeComponent();
        _player = App.Current.Services.GetRequiredService<PlayerService>();
        _player.PropertyChanged += OnPlayerChanged;
        QueuePopup.Opened += (_, _) => { QueueButton.IsHitTestVisible = false; FillQueue(); };
        QueuePopup.Closed += (_, _) => QueueButton.IsHitTestVisible = true;
        TopLine.MouseEnter += (_, _) => AnimateTopLine(6);
        TopLine.MouseLeave += (_, _) => AnimateTopLine(3);
        TopLine.SizeChanged += (_, _) => UpdateTime();
        App.Current.Services.GetRequiredService<SettingsService>().Saved += (_, _) => Dispatcher.BeginInvoke(UpdateModes);
        _sleep = App.Current.Services.GetRequiredService<SleepTimerService>();
        _sleep.Changed += (_, _) => UpdateSleep();
        UpdateAll();
    }

    /// <summary>Where MainWindow lays the video when the player is not expanded.</summary>
    public FrameworkElement VideoArea => VideoSlot;

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerService.Position):
            case nameof(PlayerService.Duration): UpdateTime(); break;
            case nameof(PlayerService.IsPlaying):
            case nameof(PlayerService.IsLoading): UpdatePlayState(); break;
            case nameof(PlayerService.IsFavorite): LikeButton.IsChecked = _player.IsFavorite; break;
            case nameof(PlayerService.Upcoming): if (QueuePopup.IsOpen) FillQueue(); UpdateButtons(); break;
            default: UpdateAll(); break;
        }
    }

    private void UpdateAll()
    {
        var t = _player.Current;
        TitleText.Text = t?.DisplayTitle ?? "";
        ArtistText.Text = t?.DisplayArtist ?? "";
        ArtImage.Background = t is { HasArtwork: true }
            ? new ImageBrush { ImageSource = (ImageSource?)new ArtworkConverter().Convert(t.AlbumArtUrl, typeof(ImageSource), "128", System.Globalization.CultureInfo.InvariantCulture), Stretch = Stretch.UniformToFill }
            : null;
        NoticeText.Text = _player.Notice;
        NoticeText.Visibility = string.IsNullOrEmpty(_player.Notice) ? Visibility.Collapsed : Visibility.Visible;
        NoticeText.ToolTip = string.IsNullOrEmpty(_player.Notice) ? null : _player.Notice + "\n" + Loc.T("player.notice_hint");
        LikeButton.IsChecked = _player.IsFavorite;
        YouTubeMark.Visibility = _player.IsVideo ? Visibility.Visible : Visibility.Collapsed;
        bool badge = !_player.IsVideo && !string.IsNullOrEmpty(_player.SourceLabel);
        SourceBadge.Visibility = badge ? Visibility.Visible : Visibility.Collapsed;
        SourceBadgeText.Text = _player.SourceLabel;
        SourceBadge.ToolTip = _player.Mode switch
        {
            PlayerMode.Local => Loc.F("player.source_file_tip", _player.LocalFile?.Path ?? ""),
            PlayerMode.Deezer => Loc.T("player.deezer_notice"),
            _ => null
        };
        ShuffleButton.IsChecked = _player.Shuffle;
        TimelineRow.Visibility = _player.IsRadio ? Visibility.Collapsed : Visibility.Visible;
        bool podcast = _player.IsPodcast;
        foreach (var b in new UIElement[] { ShuffleButton, PrevButton, NextButton, RepeatButton, AutoplayButton, PlaylistButton, QueueButton })
            b.Visibility = podcast ? Visibility.Collapsed : Visibility.Visible;
        BackButton.Visibility = ForwardButton.Visibility = podcast ? Visibility.Visible : Visibility.Collapsed;
        if (podcast)
        {
            Name(BackButton, Loc.F("podcast.back", PlayerService.PodcastBack));
            Name(ForwardButton, Loc.F("podcast.forward", PlayerService.PodcastForward));
        }
        Name(LikeButton, Loc.T(!podcast ? "player.like" : _player.IsFavorite ? "podcast.unfollow" : "podcast.follow"));
        static void Name(Control c, string text) { c.ToolTip = text; System.Windows.Automation.AutomationProperties.SetName(c, text); }
        UpdateModes();
        ExpandButton.Tag = IconView.Get(_player.IsExpanded ? "IconCornersIn" : "IconCornersOut");
        ExpandButton.ToolTip = Loc.T(_player.IsExpanded ? "player.collapse" : "player.expand");
        UpdateButtons();
        UpdatePlayState();
        UpdateTime();
    }

    /// <summary>Shuffle, repeat, autoplay and speed, in the bar and in the queue panel.</summary>
    private void UpdateModes()
    {
        Brush On(bool on) => (Brush)FindResource(on ? "SignalBrush" : "MistBrush");
        string shuffleTip = Loc.T(_player.Shuffle ? "player.shuffle_off" : "player.shuffle_on");
        string repeatTip = Loc.T(_player.Repeat switch { RepeatMode.All => "player.repeat_all", RepeatMode.One => "player.repeat_one", _ => "player.repeat_off" });
        string autoTip = Loc.T(_player.Autoplay ? "player.autoplay_off" : "player.autoplay_on");
        var repeatIcon = IconView.Get(_player.Repeat == RepeatMode.One ? "IconRepeatOnce" : "IconRepeat");
        foreach (var (b, on, tip) in new[] { (ShuffleButton as Control, _player.Shuffle, shuffleTip), (QShuffle, _player.Shuffle, shuffleTip),
                     (RepeatButton, _player.Repeat != RepeatMode.Off, repeatTip), (QRepeat, _player.Repeat != RepeatMode.Off, repeatTip),
                     (AutoplayButton, _player.Autoplay, autoTip), (QAutoplay, _player.Autoplay, autoTip) })
        {
            b.Foreground = On(on);
            b.ToolTip = tip;
        }
        RepeatButton.Tag = QRepeat.Tag = repeatIcon;

        var p = App.Current.Services.GetRequiredService<SettingsService>().GetSettings().Player;
        SpeedButton.Visibility = p.SpeedControl || _player.IsPodcast ? Visibility.Visible : Visibility.Collapsed;
        SpeedButton.Content = _player.Speed.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + "×";
        SpeedButton.ToolTip = Loc.T(_player.IsPodcast ? "podcast.speed" : _player.IsVideo ? "player.speed_tip" : "player.speed_video_only");
        SpeedButton.IsEnabled = _player.IsVideo || _player.IsPodcast;
    }

    private void UpdateButtons()
    {
        NextButton.IsEnabled = _player.HasNext;
        NextButton.Opacity = _player.HasNext ? 1 : 0.4;
    }

    private void UpdatePlayState()
    {
        PlayGlyph.Data = IconView.Get(_player.IsPlaying ? "IconPauseFill" : "IconPlayFill");
        bool pulse = _player.IsLoading && !Shell.ReduceMotion;
        if (pulse == _pulsing) return;
        _pulsing = pulse;
        var a = new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(600)) { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(a, 30);
        PlayGlyph.BeginAnimation(OpacityProperty, pulse ? a : null); // null: back to full opacity, at once
    }

    private void UpdateTime()
    {
        double d = _player.Duration, p = Math.Min(_player.Position, d > 0 ? d : _player.Position);
        if (!_dragging) PosText.Text = Clock(p);
        DurText.Text = Clock(d);
        double f = d > 0 ? Math.Clamp(p / d, 0, 1) : 0;
        if (!_dragging) Timeline.Value = f;
        TopFill.Width = TopLine.ActualWidth * f;
    }

    public static string Clock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        var t = TimeSpan.FromSeconds(Math.Floor(seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    private void AnimateTopLine(double height)
    {
        if (Shell.ReduceMotion) { TopLine.Height = height; return; }
        TopLine.BeginAnimation(HeightProperty, new DoubleAnimation(height, TimeSpan.FromMilliseconds(150)) { EasingFunction = new CubicEase() });
    }

    private void FillQueue()
    {
        var upcoming = _player.Upcoming;
        QueueCount.Text = Loc.F(upcoming.Count == 1 ? "player.items_one" : "player.items_many", upcoming.Count);
        UpdateModes();
        QueueList.ItemsSource = upcoming;
        QueueEmpty.Visibility = upcoming.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueList.Visibility = upcoming.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // ===== Events =====

    private void Play_Click(object sender, RoutedEventArgs e) => _player.TogglePlay();
    private void Next_Click(object sender, RoutedEventArgs e) => _player.Next();
    private void Prev_Click(object sender, RoutedEventArgs e) => _player.Previous();
    private void Shuffle_Click(object sender, RoutedEventArgs e) { _player.Shuffle = !_player.Shuffle; UpdateModes(); }
    private void Repeat_Click(object sender, RoutedEventArgs e)
    {
        _player.Repeat = _player.Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        UpdateModes();
    }
    private void AddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (_player.Current is { } t && !_player.IsRadio && sender is FrameworkElement b) PlaylistMenu.Open(b, t);
    }

    private void Autoplay_Click(object sender, RoutedEventArgs e) { _player.Autoplay = !_player.Autoplay; UpdateModes(); }

    private static readonly double[] Speeds = { 0.5, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2 };

    private void StepSpeed(int direction)
    {
        int i = Array.FindIndex(Speeds, s => s >= _player.Speed - 0.001);
        if (i < 0) i = Array.IndexOf(Speeds, 1.0);
        i = Math.Clamp(i + direction, 0, Speeds.Length - 1);
        _player.SetSpeed(Speeds[i]);
        UpdateModes();
    }

    /// <summary>Click: back to normal speed (or to 1.25× from normal). Wheel: step by step.</summary>
    private void Speed_Click(object sender, RoutedEventArgs e)
    {
        if (!_player.IsPodcast) { ToggleSpeed(); return; }
        var menu = new ContextMenu { PlacementTarget = SpeedButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var s in Core.Podcasts.PodcastService.Speeds)
        {
            var item = new MenuItem { Header = s.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + "×", IsChecked = Math.Abs(s - _player.Speed) < 0.01 };
            item.Click += (_, _) => { _player.SetSpeed(s); UpdateModes(); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ToggleSpeed() { _player.SetSpeed(Math.Abs(_player.Speed - 1) < 0.01 ? 1.25 : 1); UpdateModes(); }

    private void Speed_Wheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (_player.IsVideo || _player.IsPodcast) StepSpeed(Math.Sign(e.Delta));
    }

    /// <summary>Wheel over the timeline: 5 seconds forward or back.</summary>
    private void Timeline_Wheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (_player.Duration > 0) _player.Seek((_player.Position + Math.Sign(e.Delta) * 5) / _player.Duration);
    }

    private void Expand_Click(object sender, RoutedEventArgs e) => _player.IsExpanded = !_player.IsExpanded;
    private void Art_Click(object sender, MouseButtonEventArgs e) => _player.IsExpanded = true;

    /// <summary>The artist's page (not for a radio station, whose "artist" is its country or style).</summary>
    private void Artist_Click(object sender, MouseButtonEventArgs e)
    {
        if (_player.IsPodcast)
        {
            if (App.Current.Services.GetRequiredService<Core.Podcasts.PodcastService>().Find(_player.Current!.Id) is { } episode)
                (Window.GetWindow(this) as MainWindow)?.ShowPodcast(episode.Show);
        }
        else if (_player.Current is { Artist.Length: > 0 } t && !_player.IsRadio) App.Current.ShowArtist(t.Artist);
    }
    private void Close_Click(object sender, RoutedEventArgs e) => _player.Stop();

    private async void Like_Click(object sender, RoutedEventArgs e)
    {
        await _player.ToggleFavoriteAsync();
        LikeButton.IsChecked = _player.IsFavorite;
        if (_player.IsFavorite && !Shell.ReduceMotion) Pop(LikeButton);
    }

    /// <summary>The heart grows a little then settles back.</summary>
    internal static void Pop(UIElement element)
    {
        var scale = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = scale;
        var a = new DoubleAnimation(1.35, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    private void Notice_Click(object sender, MouseButtonEventArgs e)
    {
        // The notice usually means "add a YouTube key": go to the settings.
        (Window.GetWindow(this) as MainWindow)?.ShowPlaybackSettings();
    }

    private void TopLine_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TopLine.ActualWidth > 0) _player.Seek(e.GetPosition(TopLine).X / TopLine.ActualWidth);
    }

    // The whole press is followed here, from anywhere on the line: the slider alone loses the mouse when it is
    // released outside, and the line then stayed frozen.
    private void Timeline_Down(object sender, MouseButtonEventArgs e)
    {
        if (_player.Duration <= 0) return;
        Timeline.Focus();
        _dragging = Timeline.CaptureMouse();
        MoveTimeline(e);
        e.Handled = true;
    }

    private void Timeline_Move(object sender, MouseEventArgs e) { if (_dragging) MoveTimeline(e); }

    private void MoveTimeline(MouseEventArgs e)
    {
        if (Timeline.Template.FindName("PART_Track", Timeline) is not System.Windows.Controls.Primitives.Track track) return;
        double at = track.ValueFromPoint(e.GetPosition(track));
        if (!double.IsFinite(at)) return;
        Timeline.Value = Math.Clamp(at, 0, 1);
        PosText.Text = Clock(Timeline.Value * _player.Duration);
    }

    private void Timeline_Lost(object sender, MouseEventArgs e) => _dragging = false;

    /// <summary>Left and right arrows: 5 seconds back or forward.</summary>
    private void Timeline_Key(object sender, KeyEventArgs e)
    {
        int step = e.Key switch { Key.Left or Key.Down => -5, Key.Right or Key.Up => 5, _ => 0 };
        if (step == 0) return;
        e.Handled = true;
        if (_player.Duration > 0) _player.Seek((_player.Position + step) / _player.Duration);
    }

    private void Timeline_Up(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        double at = Timeline.Value;
        Timeline.ReleaseMouseCapture();
        _player.Seek(at);
        e.Handled = true;
    }

    private void QueueList_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(QueueList, d) is ListBoxItem { DataContext: Track t })
        {
            QueueButton.IsChecked = false;
            _player.JumpTo(t);
        }
    }

    // ===== Sleep timer =====

    private void UpdateSleep()
    {
        bool on = _sleep.IsActive;
        SleepText.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        SleepText.Text = _sleep.EndOfTrack ? Loc.T("sleep.end_short") : _sleep.Remaining is { } left ? SleepTimer.Format(left) : "";
        SleepIcon.SetResourceReference(IconView.ForegroundProperty, on ? "SignalBrush" : "MistBrush");
        SleepButton.ToolTip = on ? Loc.F("sleep.active", SleepText.Text) : Loc.T("sleep.title");
    }

    private void Sleep_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SleepButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        menu.Items.Add(new MenuItem { Header = Loc.T("sleep.title"), IsEnabled = false });
        foreach (var minutes in SleepTimer.Choices)
        {
            var item = new MenuItem { Header = minutes < 60 ? Loc.F("unit.minutes", minutes) : minutes % 60 == 0 && minutes == 60 ? Loc.T("unit.hour") : minutes % 60 == 0 ? Loc.F("unit.hours", minutes / 60) : Loc.F("sleep.hours_minutes", minutes / 60, minutes % 60) };
            item.Click += (_, _) => _sleep.StartMinutes(minutes);
            menu.Items.Add(item);
        }
        var end = new MenuItem { Header = Loc.T("sleep.end_of_track"), IsChecked = _sleep.EndOfTrack };
        end.Click += (_, _) => _sleep.StartEndOfTrack();
        menu.Items.Add(end);
        if (_sleep.IsActive)
        {
            menu.Items.Add(new Separator());
            var off = new MenuItem { Header = Loc.T("sleep.off") };
            off.Click += (_, _) => _sleep.Cancel();
            menu.Items.Add(off);
        }
        menu.IsOpen = true;
    }
}
