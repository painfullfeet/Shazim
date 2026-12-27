using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.App.Views;

namespace Shazim.App;

public partial class MainWindow : Window
{
    private const double RailWide = 240, RailNarrow = 76;

    private readonly IServiceProvider _services;
    private readonly AutoShazamService _auto;
    private readonly SettingsService _settings;
    private readonly PlayerService _player;
    private readonly MediaControlsService _mediaControls;
    private readonly Dictionary<string, UserControl> _views = new();
    private readonly Dictionary<RadioButton, string> _navKeys = new();
    private bool _collapsed;
    private Storyboard? _autoPulse;

    public MainWindow(IServiceProvider services)
    {
        _services = services;
        _auto = services.GetRequiredService<AutoShazamService>();
        _settings = services.GetRequiredService<SettingsService>();
        _player = services.GetRequiredService<PlayerService>();
        _mediaControls = services.GetRequiredService<MediaControlsService>();
        InitializeComponent();
        // Media keys and the Windows media flyout, from any application, even while the window starts hidden in the tray
        // (Attach creates the window handle without showing the window).
        _mediaControls.Attach(this);
        _player.Attach(Video);
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.HasTrack) or nameof(PlayerService.IsExpanded) or nameof(PlayerService.Mode) or nameof(PlayerService.ShowsWebPlayer)) UpdatePlayerLayout();
        };
        LayoutUpdated += (_, _) => PlaceVideo();
        // The video player's page takes seconds to load the first time: loaded once the window is up, not at the first song.
        ContentRendered += async (_, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (_settings.GetSettings().Player.UseYtDlp && !App.Current.IsExiting) await Video.EnsureReadyAsync();
        };
        UpdatePlayerLayout();

        _navKeys[NavHome] = "mainwin.ecouter";
        _navKeys[NavLibrary] = "mainwin.bibliotheque";
        _navKeys[NavSearch] = "mainwin.rechercher";
        _navKeys[NavPlaylists] = "mainwin.playlists";
        _navKeys[NavRadio] = "mainwin.radio";
        _navKeys[NavPodcasts] = "mainwin.podcasts";
        _navKeys[NavStats] = "mainwin.statistiques";
        _navKeys[NavSettings] = "mainwin.reglages";
        // On the artist page no menu item changes state: a click on any item (even the checked one) leaves it.
        foreach (var nav in _navKeys.Keys) nav.Click += (s, _) => { if (Host.Content is ArtistView) Navigate(KeyOf((RadioButton)s)); };

        BrandLogo.Source = Brand.Logo;
        _podcasts = services.GetRequiredService<Core.Podcasts.PodcastService>();
        _podcasts.ShowsChanged += (_, _) => Dispatcher.BeginInvoke(UpdatePodcastBadge);
        _auto.StatusChanged += (_, _) => Dispatcher.BeginInvoke(UpdateAutoStatus);
        UpdateAutoStatus();
        StateChanged += (_, _) => UpdateMaximizeState();
        // Small window with the player open: the menu and Auto Shazim come first, so these two step aside.
        // ponytail: fixed height for 8 menu items; raise it when the menu grows.
        Rail.SizeChanged += (_, _) => SupportPanel.Visibility = Rail.ActualHeight >= 611 ? Visibility.Visible : Visibility.Collapsed;

        // The big player covers the page only: any menu item brings the page back.
        NavPanel.PreviewMouseLeftButtonDown += (_, _) => _player.IsExpanded = false;
        SetSidebar(_settings.GetSettings().General.SidebarCollapsed, animate: false);
        Navigate("home", animate: false);
        PreviewKeyDown += OnPreviewKeyDown;
    }

    // ===== Navigation =====

    public void Navigate(string key) => Navigate(key, animate: true);

    private void Navigate(string key, bool animate)
    {
        if (!_views.TryGetValue(key, out var view))
        {
            view = key switch
            {
                "library" => new LibraryView(_services),
                "search" => new SearchView(_services),
                "playlists" => new PlaylistsView(_services),
                "radio" => new RadioView(_services),
                "podcasts" => new PodcastsView(_services),
                "stats" => new StatsView(_services),
                "settings" => new SettingsView(_services),
                _ => new HomeView(_services)
            };
            _views[key] = view;
        }

        bool changed = Host.Content != view;
        Host.Content = view;
        if (view is IRefreshable r) _ = r.RefreshAsync();

        // Short rise-and-fade so the change of page reads as movement, not a flash.
        if (changed && animate && !Shell.ReduceMotion)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            Host.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            HostShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        }

        var nav = key switch
        {
            "library" => NavLibrary,
            "search" => NavSearch,
            "playlists" => NavPlaylists,
            "radio" => NavRadio,
            "podcasts" => NavPodcasts,
            "stats" => NavStats,
            "settings" => NavSettings,
            _ => NavHome
        };
        if (nav.IsChecked != true) nav.IsChecked = true;
    }

    private string KeyOf(RadioButton nav) =>
        nav == NavLibrary ? "library" : nav == NavSearch ? "search" : nav == NavPlaylists ? "playlists" : nav == NavRadio ? "radio" : nav == NavPodcasts ? "podcasts" : nav == NavStats ? "stats" : nav == NavSettings ? "settings" : "home";

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        var key = KeyOf((RadioButton)sender);
        if (Host.Content != (_views.TryGetValue(key, out var v) ? v : null))
            Navigate(key);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _fullScreen)
        {
            SetFullScreen(false);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && DialogLayer.Visibility != Visibility.Visible && _player.IsExpanded)
        {
            _player.IsExpanded = false;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && DialogLayer.Visibility == Visibility.Visible)
        {
            CloseTrack();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _player.IsExpanded)
        {
            _player.IsExpanded = false;
            e.Handled = true;
            return;
        }
        // Windows already sends the media keys to the media controls: handling them here too would toggle twice.
        if (!_mediaControls.IsActive) switch (e.Key)
        {
            case Key.MediaPlayPause: _player.TogglePlay(); e.Handled = true; return;
            case Key.MediaNextTrack: _player.Next(); e.Handled = true; return;
            case Key.MediaPreviousTrack: _player.Previous(); e.Handled = true; return;
            case Key.MediaStop: _player.Pause(); e.Handled = true; return;
        }
        if (e.Key == Key.F11)
        {
            ToggleFullView();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.B)
        {
            SetSidebar(!_collapsed, animate: true);
            e.Handled = true;
            return;
        }
        string? key = e.Key switch
        {
            Key.D1 or Key.NumPad1 => "search",
            Key.D2 or Key.NumPad2 => "home",
            Key.D3 or Key.NumPad3 => "library",
            Key.D4 or Key.NumPad4 => "playlists",
            Key.D5 or Key.NumPad5 => "radio",
            Key.D6 or Key.NumPad6 => "podcasts",
            Key.D7 or Key.NumPad7 => "stats",
            Key.D8 or Key.NumPad8 => "settings",
            _ => null
        };
        if (key != null)
        {
            CloseTrack();
            Navigate(key);
            e.Handled = true;
        }
    }

    /// <summary>After a language change: rebuild pages whose texts are set from code.</summary>
    public void RebuildViews()
    {
        string current = Host.Content == null ? "home" : _views.FirstOrDefault(kv => kv.Value == Host.Content).Key ?? "home";
        CloseTrack();
        DialogHost.Content = null;
        _dialogView = null;
        _artistView = null;
        Host.Content = null;
        foreach (var view in _views.Values.OfType<IDisposable>()) view.Dispose();
        _views.Clear();
        SetSidebar(_collapsed, animate: false);
        UpdateAutoStatus();
        Navigate(current, animate: false);
    }

    // ===== Lecteur =====

    /// <summary>Opens the settings at the YouTube key.</summary>
    public void ShowPlaybackSettings()
    {
        _player.IsExpanded = false;
        CloseTrack();
        Navigate("settings");
        if (_views.TryGetValue("settings", out var v) && v is SettingsView sv)
            Dispatcher.BeginInvoke(sv.FocusPlayback, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void UpdatePlayerLayout()
    {
        Bar.Visibility = _player.HasTrack ? Visibility.Visible : Visibility.Collapsed;
        bool expanded = _player.IsExpanded;
        if (!expanded && _fullScreen) SetFullScreen(false);
        if (expanded != (Expanded.Visibility == Visibility.Visible))
        {
            Expanded.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            if (expanded && !Shell.ReduceMotion)
                Expanded.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        }
        PlaceVideo();
    }

    private Rect _videoRect;

    /// <summary>
    /// The video is a native window drawn above WPF: lay it exactly over its slot, and hide it
    /// whenever something must show on top (track sheet, update card) or nothing is playing.
    /// </summary>
    private void PlaceVideo()
    {
        FrameworkElement slot = _player.IsExpanded ? Expanded.VideoArea : Bar.VideoArea;
        bool show = _player.ShowsWebPlayer && slot.IsVisible && slot.ActualWidth > 4 &&
                    DialogLayer.Visibility != Visibility.Visible && UpdateLayer.Visibility != Visibility.Visible &&
                    WindowState != WindowState.Minimized;
        if (show)
        {
            var r = slot.TransformToVisual(VideoCanvas).TransformBounds(new Rect(slot.RenderSize));
            if (r != _videoRect)
            {
                _videoRect = r;
                Canvas.SetLeft(Video, Math.Round(r.X));
                Canvas.SetTop(Video, Math.Round(r.Y));
                Video.Width = Math.Max(16, Math.Round(r.Width));
                Video.Height = Math.Max(9, Math.Round(r.Height));
            }
        }
        var v = show ? Visibility.Visible : Visibility.Hidden;
        if (Video.Visibility != v) Video.Visibility = v;
        // The radio map too is a native window.
        if (Host.Content is RadioView radio)
            radio.CoverMap(_player.IsExpanded || DialogLayer.Visibility == Visibility.Visible || UpdateLayer.Visibility == Visibility.Visible);
    }

    // ===== Barre latérale =====

    private void Collapse_Click(object sender, RoutedEventArgs e) => SetSidebar(!_collapsed, animate: true);

    /// <summary>Icons-only rail, so the content gets the whole width.</summary>
    private void SetSidebar(bool collapsed, bool animate)
    {
        _collapsed = collapsed;
        double target = collapsed ? RailNarrow : RailWide;

        if (animate && !Shell.ReduceMotion)
        {
            var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(collapsed ? 200 : 240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            };
            Rail.BeginAnimation(WidthProperty, anim);
        }
        else
        {
            Rail.BeginAnimation(WidthProperty, null);
            Rail.Width = target;
        }

        BrandText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        AutoCard.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        AutoMini.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        SupportPanel.Columns = collapsed ? 1 : 2;
        DonateLabel.Visibility = ShareLabel.Visibility = AutoCard.Visibility;

        // Collapsed: only the toggle stays at the top, centred in the narrow rail.
        BrandMark.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(CollapseButton, collapsed ? 0 : 2);
        Grid.SetColumnSpan(CollapseButton, collapsed ? 3 : 1);
        CollapseButton.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        CollapseButton.ToolTip = Loc.T(collapsed ? "mainwin.expand_sidebar_ctrl" : "mainwin.reduire_la_barre_laterale_ctrl");
        System.Windows.Automation.AutomationProperties.SetName(CollapseButton,
            Loc.T(collapsed ? "mainwin.expand_sidebar" : "mainwin.reduire_la_barre_laterale"));

        foreach (var (nav, key) in _navKeys)
        {
            var label = Loc.T(key);
            nav.Content = collapsed ? null : label;
            nav.ToolTip = collapsed ? label : null;
        }
        UpdatePodcastBadge();

        var s = _settings.GetSettings();
        if (s.General.SidebarCollapsed != collapsed)
        {
            s.General.SidebarCollapsed = collapsed;
            _settings.Save();
        }
    }

    private readonly Core.Podcasts.PodcastService _podcasts;

    /// <summary>The number beside "Podcasts": on the icon's corner when the menu only shows icons.</summary>
    private void UpdatePodcastBadge()
    {
        int n = _podcasts.NewCount;
        PodcastBadgeText.Text = n > 99 ? "99+" : n.ToString();
        PodcastBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        PodcastBadge.VerticalAlignment = _collapsed ? VerticalAlignment.Top : VerticalAlignment.Center;
        PodcastBadge.Margin = _collapsed ? new Thickness(0, 3, 0, 0) : new Thickness(0, 0, 12, 0);
        System.Windows.Automation.AutomationProperties.SetHelpText(NavPodcasts, n > 0 ? Loc.F("podcast.new_count", n) : "");
    }

    /// <summary>Opens a podcast's page (from the player).</summary>
    public void ShowPodcast(Core.Podcasts.PodcastShow show)
    {
        _player.IsExpanded = false;
        CloseTrack();
        Navigate("podcasts");
        if (Host.Content is PodcastsView view) view.Open(show);
    }

    private void Donate_Click(object sender, RoutedEventArgs e) => Shell.Open(Shell.DonateUrl);

    private async void Share_Click(object sender, RoutedEventArgs e)
    {
        if (!Shell.ShareApp()) return;
        // The button itself answers: a check mark and "Copied" for two seconds.
        ShareIcon.Data = (Geometry)FindResource("IconCheck");
        ShareLabel.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("[share.copied]") { Source = Loc.Instance });
        await Task.Delay(2000);
        ShareIcon.Data = (Geometry)FindResource("IconShareNetwork");
        ShareLabel.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("[share.button]") { Source = Loc.Instance });
    }

    /// <summary>F11: maximised window with the rail tucked away, or back to normal.</summary>
    private void ToggleFullView()
    {
        if (_player.IsExpanded) { SetFullScreen(!_fullScreen); return; }
        bool full = WindowState == WindowState.Maximized && _collapsed;
        if (full)
        {
            WindowState = WindowState.Normal;
            SetSidebar(false, animate: true);
        }
        else
        {
            WindowState = WindowState.Maximized;
            SetSidebar(true, animate: true);
        }
    }

    private bool _fullScreen;
    private WindowState _stateBefore;

    /// <summary>The big player on the whole screen: only the picture, the lyrics and the playback bar are left.</summary>
    public void SetFullScreen(bool on)
    {
        if (on == _fullScreen) return;
        _fullScreen = on;
        Rail.Visibility = CaptionPanel.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        CaptionRow.Height = new GridLength(on ? 12 : 40);
        if (on) _stateBefore = WindowState;
        WindowState = WindowState.Normal; // a window already maximised would keep clear of the taskbar
        WindowStyle = on ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        ResizeMode = on ? ResizeMode.NoResize : ResizeMode.CanResize;
        WindowState = on ? WindowState.Maximized : _stateBefore;
        Expanded.FullScreen = on;
    }

    private void Full_Click(object sender, RoutedEventArgs e) => ToggleFullView();

    /// <summary>Settings, at the concerts (city and Ticketmaster key).</summary>
    public void ShowConcertSettings()
    {
        _player.IsExpanded = false;
        CloseTrack();
        Navigate("settings");
        if (_views.TryGetValue("settings", out var v) && v is SettingsView sv) sv.FocusConcerts();
    }

    /// <summary>Search page, "New releases" tab.</summary>
    public void ShowNewReleases()
    {
        _player.IsExpanded = false;
        CloseTrack();
        Navigate("search");
        if (_views.TryGetValue("search", out var v) && v is SearchView sv) sv.ShowReleasesTab();
    }

    // ===== Page artiste =====

    private ArtistView? _artistView;
    private string _beforeArtist = "home";

    /// <summary>Opens the artist page over the current page; Back returns to it.</summary>
    public void ShowArtist(string artist)
    {
        if (string.IsNullOrWhiteSpace(artist)) return;
        _player.IsExpanded = false;
        CloseTrack();
        if (_artistView == null)
        {
            _artistView = new ArtistView(_services);
            _artistView.BackRequested += (_, _) => Navigate(_beforeArtist);
        }
        if (Host.Content != _artistView)
        {
            _beforeArtist = _views.FirstOrDefault(kv => kv.Value == Host.Content).Key ?? "home";
            Host.Content = _artistView;
            if (!Shell.ReduceMotion)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                Host.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
                HostShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            }
        }
        _ = _artistView.ShowAsync(artist);
    }

    // ===== Fiche morceau =====

    private TrackDetailView? _dialogView;

    /// <summary>Opens the track sheet over the current page.</summary>
    public async void ShowTrack(Core.Models.Track track)
    {
        _player.IsExpanded = false;
        if (_dialogView == null)
        {
            _dialogView = new TrackDetailView(_services, showHistory: true, allowDelete: true);
            _dialogView.Deleted += (_, _) => CloseTrack();
            DialogHost.Content = _dialogView;
        }

        // Reload so counts and dates are current.
        var library = _services.GetRequiredService<Core.Services.LibraryService>();
        var fresh = await library.GetTrackAsync(track.Id) ?? track;
        await _dialogView.ShowAsync(fresh);

        DialogLayer.Visibility = Visibility.Visible;
        if (!Shell.ReduceMotion)
        {
            var ease = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut };
            var grow = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease };
            DialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            DialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            DialogShift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            DialogLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            _dialogView.PlayReveal();
        }
        DialogCard.Focus();
    }

    public void CloseTrack()
    {
        if (DialogLayer.Visibility != Visibility.Visible) return;
        if (Shell.ReduceMotion)
        {
            DialogLayer.Visibility = Visibility.Collapsed;
            return;
        }
        // Exit faster than entry.
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(130));
        fade.Completed += (_, _) =>
        {
            DialogLayer.Visibility = Visibility.Collapsed;
            DialogLayer.BeginAnimation(OpacityProperty, null);
        };
        DialogShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, TimeSpan.FromMilliseconds(130)));
        DialogLayer.BeginAnimation(OpacityProperty, fade);
    }

    private void DialogBackdrop_Click(object sender, MouseButtonEventArgs e) => CloseTrack();
    private void DialogClose_Click(object sender, RoutedEventArgs e) => CloseTrack();

    // ===== Mise à jour =====

    private Core.Updates.ReleaseInfo? _pendingUpdate;

    /// <summary>Shows the "update available" card now, or the next time the window is shown.</summary>
    public void ShowUpdate(Core.Updates.ReleaseInfo release)
    {
        if (!IsVisible)
        {
            _pendingUpdate = release;
            IsVisibleChanged -= ShowPendingUpdate;
            IsVisibleChanged += ShowPendingUpdate;
            return;
        }
        var dialog = new UpdateDialog(_services.GetRequiredService<UpdateService>(), release);
        dialog.Dismissed += (_, _) => { UpdateLayer.Visibility = Visibility.Collapsed; UpdateHost.Content = null; };
        UpdateHost.Content = dialog;
        UpdateLayer.Visibility = Visibility.Visible;
        dialog.PlayEntrance();
    }

    private void ShowPendingUpdate(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || _pendingUpdate == null) return;
        IsVisibleChanged -= ShowPendingUpdate;
        var release = _pendingUpdate;
        _pendingUpdate = null;
        Dispatcher.BeginInvoke(() => ShowUpdate(release));
    }

    // ===== Auto Shazim =====

    private void UpdateAutoStatus()
    {
        AutoToggle.IsChecked = _auto.IsEnabled;
        AutoMini.IsChecked = _auto.IsEnabled;
        AutoStatusText.Text = _auto.StatusText;
        AutoMini.ToolTip = Loc.T("mainwin.auto_shazim") + " : " + _auto.StatusText;
        AutoDot.Fill = (Brush)FindResource(_auto.State switch
        {
            AutoShazamState.Listening or AutoShazamState.Searching => "WaveBrush",
            AutoShazamState.Waiting => "SignalBrush",
            _ => "MistBrush"
        });

        // A soft beacon around the dot while Auto Shazim is on.
        bool on = _auto.IsEnabled && !Shell.ReduceMotion;
        if (on && _autoPulse == null)
        {
            _autoPulse = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(_autoPulse, 30);
            var t = TimeSpan.FromSeconds(1.8);
            foreach (var prop in new[] { "ScaleX", "ScaleY" })
            {
                var a = new DoubleAnimation(1, 2.6, t) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
                Storyboard.SetTarget(a, AutoPulse);
                Storyboard.SetTargetProperty(a, new PropertyPath($"(UIElement.RenderTransform).(ScaleTransform.{prop})"));
                _autoPulse.Children.Add(a);
            }
            var f = new DoubleAnimation(0.6, 0, t);
            Storyboard.SetTarget(f, AutoPulse);
            Storyboard.SetTargetProperty(f, new PropertyPath(OpacityProperty));
            _autoPulse.Children.Add(f);
            _autoPulse.Begin(this, true);
        }
        else if (!on && _autoPulse != null)
        {
            _autoPulse.Stop(this);
            _autoPulse = null;
            AutoPulse.Opacity = 0;
        }
    }

    private void AutoToggle_Click(object sender, RoutedEventArgs e) => _auto.SetEnabled(AutoToggle.IsChecked == true);
    private void AutoMini_Click(object sender, RoutedEventArgs e) => _auto.SetEnabled(AutoMini.IsChecked == true);

    // ===== Fenêtre =====

    private void UpdateMaximizeState()
    {
        // A maximized chrome-less window overflows the screen by the resize border.
        bool max = WindowState == WindowState.Maximized;
        RootBorder.Margin = max ? new Thickness(7) : new Thickness(0);
        MaxButton.Tag = FindResource(max ? "IconCopySimple" : "IconSquare");
        MaxButton.ToolTip = Loc.T(max ? "mainwin.restaurer" : "mainwin.agrandir");
    }

    private void Mini_Click(object sender, RoutedEventArgs e)
    {
        App.Current.ShowMiniWindow();
        Hide();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!App.Current.IsExiting)
        {
            // Keep running in the notification area (or exit, depending on settings).
            e.Cancel = true;
            Hide();
            App.Current.OnMainWindowClosing();
        }
        base.OnClosing(e);
    }
}

/// <summary>Views that reload their data when shown.</summary>
public interface IRefreshable
{
    Task RefreshAsync();
}
