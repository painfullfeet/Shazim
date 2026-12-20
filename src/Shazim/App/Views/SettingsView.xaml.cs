using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Interfaces;
using Shazim.Core.Services;

namespace Shazim.App.Views;

public partial class SettingsView : UserControl, IRefreshable
{
    private readonly SettingsService _settings;
    private readonly IAudioCaptureService _capture;
    private readonly LibraryService _library;
    private readonly UpdateService _updates;
    private readonly List<RadioButton> _accentButtons = new();
    private bool _loading;
    private bool _testing;

    public SettingsView(IServiceProvider services)
    {
        _settings = services.GetRequiredService<SettingsService>();
        _capture = services.GetRequiredService<IAudioCaptureService>();
        _library = services.GetRequiredService<LibraryService>();
        _updates = services.GetRequiredService<UpdateService>();
        InitializeComponent();
        BuildCategories();
        // The tray menu can switch the desktop lyrics too: keep the switches in step, or the next save here undoes it.
        _settings.Saved += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            var l = _settings.GetSettings().Lyrics;
            bool was = _loading;
            _loading = true;
            DesktopLyricsSwitch.IsChecked = l.Desktop;
            LyricsSwitch.IsChecked = l.Enabled;
            _loading = was;
        });

        string Sec(int n) => Loc.F("unit.seconds", n);
        string Min(int n) => n == 1 ? Loc.T("unit.minute") : Loc.F("unit.minutes", n);
        string Hour(int n) => n == 1 ? Loc.T("unit.hour") : Loc.F("unit.hours", n);
        Fill(ListenCombo, (8000, Sec(8)), (12000, Loc.F("unit.seconds_recommended", 12)), (16000, Sec(16)), (20000, Sec(20)));
        Fill(IntervalCombo, (5000, Sec(5)), (15000, Sec(15)), (30000, Sec(30)), (60000, Min(1)), (120000, Min(2)), (300000, Min(5)));
        Fill(DuplicateCombo, (5, Min(5)), (15, Min(15)), (30, Min(30)), (60, Hour(1)), (180, Hour(3)), (1440, Hour(24)));
        Fill(WidgetLinesCombo, (1, Loc.T("widget.lines_1")), (2, Loc.T("widget.lines_2")), (3, Loc.T("widget.lines_3")));
        foreach (var size in LyricsLook.Sizes) LyricsSizeCombo.Items.Add(new ComboBoxItem { Content = Loc.T("lyrics.size_" + size), Tag = size });
        foreach (var align in LyricsLook.Alignments) LyricsAlignCombo.Items.Add(new ComboBoxItem { Content = Loc.T("lyrics.align_" + align), Tag = align });
        BuildLanguages();
        AboutLogo.Source = Brand.Logo;
        VersionText.Text = Loc.F("about.version", AppVersion());
        if (Core.AppPaths.IsPortable) VersionText.Text += " · " + Loc.T("about.portable");
        BuildAccentButtons();
    }

    private static void Fill(ComboBox combo, params (int Value, string Label)[] items)
    {
        foreach (var (value, label) in items)
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = value });
    }

    private static void SelectValue(ComboBox combo, int value)
    {
        var items = combo.Items.Cast<ComboBoxItem>().ToList();
        combo.SelectedItem = items.FirstOrDefault(i => (int)i.Tag == value) ?? items.OrderBy(i => Math.Abs((int)i.Tag - value)).First();
    }

    private static int SelectedValue(ComboBox combo, int fallback) =>
        combo.SelectedItem is ComboBoxItem { Tag: int v } ? v : fallback;

    /// <summary>One round swatch per accent colour.</summary>
    private void BuildAccentButtons()
    {
        foreach (var accent in ThemeService.Accents)
        {
            var swatch = new Grid { Width = 34, Height = 34 };
            var ring = new System.Windows.Shapes.Ellipse { StrokeThickness = 2, Opacity = 0 };
        ring.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "PaperBrush");
            swatch.Children.Add(ring);
            swatch.Children.Add(new System.Windows.Shapes.Ellipse { Margin = new Thickness(5), Fill = new SolidColorBrush(accent.Main) });

            var button = new RadioButton
            {
                GroupName = "accent", Tag = accent.Key, ToolTip = Loc.T("accent." + accent.Key), Margin = new Thickness(4, 0, 0, 0), Cursor = Cursors.Hand,
                Content = swatch, FocusVisualStyle = (Style)FindResource("FocusRing")
            };
            AutomationPropertiesHelper.SetName(button, Loc.T("settings.couleur") + " " + Loc.T("accent." + accent.Key));
            button.Template = SwatchTemplate();
            button.Checked += (_, _) => ring.Opacity = 1;
            button.Unchecked += (_, _) => ring.Opacity = 0;
            button.Click += (_, _) => SetAccent(accent.Key);
            _accentButtons.Add(button);
            AccentList.Items.Add(button);
        }
        var custom = CustomSwatch();
        _accentButtons.Add(custom);
        AccentList.Items.Add(custom);
    }

    private static ControlTemplate SwatchTemplate()
    {
        var template = new ControlTemplate(typeof(RadioButton));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        template.VisualTree = presenter;
        return template;
    }

    private void SetAccent(string key)
    {
        var g = _settings.GetSettings().General;
        g.Accent = key;
        ThemeService.ApplyAccent(key, g.CustomAccent);
        UpdateAccentUi();
        ShowSaved(Loc.T("settings.saved"));
        _settings.Save();
    }

    /// <summary>The last swatch: a rainbow ring that opens the hue slider and the hex field.</summary>
    private RadioButton CustomSwatch()
    {
        var swatch = new Grid { Width = 34, Height = 34 };
        var ring = new System.Windows.Shapes.Ellipse { StrokeThickness = 2, Opacity = 0 };
        ring.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "PaperBrush");
        var rainbow = new System.Windows.Shapes.Ellipse
        {
            Margin = new Thickness(5), StrokeThickness = 4,
            Stroke = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0xF2, 0x33, 0x3D), 0), new(Color.FromRgb(0xF2, 0xE8, 0x33), 0.25),
                new(Color.FromRgb(0x33, 0xE5, 0xF2), 0.5), new(Color.FromRgb(0xE5, 0x33, 0xF2), 0.75), new(Color.FromRgb(0xF2, 0x33, 0x3D), 1)
            }, 0)
        };
        _customDot = new System.Windows.Shapes.Ellipse { Margin = new Thickness(11) };
        swatch.Children.Add(ring);
        swatch.Children.Add(rainbow);
        swatch.Children.Add(_customDot);

        var button = new RadioButton
        {
            GroupName = "accent", Tag = ThemeService.CustomKey, ToolTip = Loc.T("theme.custom"), Margin = new Thickness(4, 0, 0, 0),
            Cursor = Cursors.Hand, Content = swatch, FocusVisualStyle = (Style)FindResource("FocusRing"), Template = SwatchTemplate()
        };
        AutomationPropertiesHelper.SetName(button, Loc.T("settings.couleur") + " " + Loc.T("theme.custom"));
        button.Checked += (_, _) => ring.Opacity = 1;
        button.Unchecked += (_, _) => ring.Opacity = 0;
        button.Click += (_, _) => SetAccent(ThemeService.CustomKey);
        return button;
    }

    private System.Windows.Shapes.Ellipse? _customDot;

    private void UpdateAccentUi()
    {
        var g = _settings.GetSettings().General;
        bool custom = g.Accent == ThemeService.CustomKey;
        var color = ThemeService.ParseHex(g.CustomAccent) ?? Colors.HotPink;
        foreach (var b in _accentButtons) b.IsChecked = (string)b.Tag == (custom ? ThemeService.CustomKey : ThemeService.Find(g.Accent).Key);
        AccentName.Text = custom ? Loc.T("theme.custom") + " · " + ThemeService.ToHex(color) : Loc.T("accent." + ThemeService.Find(g.Accent).Key);
        CustomAccentRow.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (_customDot != null) _customDot.Fill = new SolidColorBrush(color);
        _syncingHue = true;
        HueSlider.Value = ThemeService.HueOf(color);
        _syncingHue = false;
        if (!HexBox.IsKeyboardFocused) HexBox.Text = ThemeService.ToHex(color);
    }

    private bool _syncingHue;

    private void Hue_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingHue || _loading || !IsLoaded) return;
        SetCustomColor(ThemeService.FromHue(e.NewValue));
    }

    private void Hex_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Hex_Commit(sender, e);
    }

    private void Hex_Commit(object sender, RoutedEventArgs e)
    {
        if (ThemeService.ParseHex(HexBox.Text) is { } c) SetCustomColor(c);
        else HexBox.Text = _settings.GetSettings().General.CustomAccent;
    }

    private void SetCustomColor(Color c)
    {
        var g = _settings.GetSettings().General;
        g.CustomAccent = ThemeService.ToHex(c);
        g.Accent = ThemeService.CustomKey;
        ThemeService.ApplyAccent(g.Accent, g.CustomAccent);
        UpdateAccentUi();
        HexBox.Text = g.CustomAccent;
        ShowSaved(Loc.T("settings.saved"));
        _settings.Save();
    }

    private void WidgetOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WidgetOpacityText != null) WidgetOpacityText.Text = $"{Math.Round(e.NewValue * 100)} %";
        if (_loading || !IsLoaded) return;
        _settings.GetSettings().Widget.Opacity = Math.Round(e.NewValue, 2);
        _settings.Save(); // the widget follows live
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        var mode = ThemeMidnight.IsChecked == true ? ThemeMode.Midnight
            : ThemeLight.IsChecked == true ? ThemeMode.Light
            : ThemeSystem.IsChecked == true ? ThemeMode.System
            : ThemeAscii.IsChecked == true ? ThemeMode.Ascii : ThemeMode.Night;
        var g = _settings.GetSettings().General;
        if (g.Theme == mode) return;
        g.Theme = mode;
        ThemeService.ApplyTheme(mode);
        ShowSaved(Loc.T("settings.saved"));
        _settings.Save();
    }

    public async Task RefreshAsync()
    {
        _loading = true;
        try
        {
            var s = _settings.GetSettings();

            var devices = await _capture.GetDevicesAsync();
            var outputs = devices.Where(d => !d.IsInput).ToList();
            var mics = devices.Where(d => d.IsInput).ToList();
            OutputCombo.ItemsSource = outputs;
            MicCombo.ItemsSource = mics;
            OutputCombo.SelectedItem = outputs.FirstOrDefault(d => d.Id == s.Audio.OutputDeviceId) ?? outputs.FirstOrDefault();
            MicCombo.SelectedItem = mics.FirstOrDefault(d => d.Id == s.Audio.MicDeviceId) ?? mics.FirstOrDefault();

            SourcePc.IsChecked = s.Audio.Source == AudioSource.Pc;
            SourceMic.IsChecked = s.Audio.Source == AudioSource.Mic;
            SourceBoth.IsChecked = s.Audio.Source == AudioSource.Both;
            UpdateSourceRows(s.Audio.Source);

            SelectValue(ListenCombo, s.Audio.CaptureDurationMs);
            SelectValue(IntervalCombo, s.AutoShazam.IntervalMs);
            SelectValue(DuplicateCombo, s.AutoShazam.DuplicateWindowMinutes);

            UpdateAccentUi();
            ThemeNight.IsChecked = s.General.Theme == ThemeMode.Night;
            ThemeMidnight.IsChecked = s.General.Theme == ThemeMode.Midnight;
            ThemeLight.IsChecked = s.General.Theme == ThemeMode.Light;
            ThemeSystem.IsChecked = s.General.Theme == ThemeMode.System;
            ThemeAscii.IsChecked = s.General.Theme == ThemeMode.Ascii;

            EffectAura.IsChecked = s.General.ButtonEffect == ButtonEffect.Aura;
            EffectPulse.IsChecked = s.General.ButtonEffect == ButtonEffect.Pulse;
            EffectOff.IsChecked = s.General.ButtonEffect == ButtonEffect.Off;
            EffectWaves.IsChecked = s.General.ButtonEffect == ButtonEffect.Waves;
            EffectParticles.IsChecked = s.General.ButtonEffect == ButtonEffect.Particles;
            EffectNeon.IsChecked = s.General.ButtonEffect == ButtonEffect.Neon;
            AutoStartSwitch.IsChecked = s.AutoShazam.AutoStart;
            NotifyPopup.IsChecked = s.Notifications.Style == NotificationStyle.Popup;
            NotifyWindows.IsChecked = s.Notifications.Style == NotificationStyle.Windows;
            NotifyNone.IsChecked = s.Notifications.Style == NotificationStyle.None;
            NotifySoundSwitch.IsChecked = s.Notifications.Sound;
            NotifySoundSwitch.IsEnabled = s.Notifications.Style == NotificationStyle.Windows;
            AutoOnlySwitch.IsChecked = s.Notifications.AutoOnly;
            AutoOnlySwitch.IsEnabled = s.Notifications.Enabled;
            NewReleasesSwitch.IsChecked = s.Notifications.NewReleases;
            WidgetOpacitySlider.Value = s.Widget.Opacity;
            WidgetOpacityText.Text = $"{Math.Round(s.Widget.Opacity * 100)} %";
            WidgetLyricsSwitch.IsChecked = s.Widget.ShowLyrics;
            SelectValue(WidgetLinesCombo, s.Widget.LyricLines);
            Select(LyricsSizeCombo, s.Lyrics.Size);
            Select(LyricsAlignCombo, s.Lyrics.Align);
            LyricsSwitch.IsChecked = s.Lyrics.Enabled;
            DesktopLyricsSwitch.IsChecked = s.Lyrics.Desktop;
            HotkeysSwitch.IsChecked = s.Hotkeys.Enabled;
            IdentifyHotkeyBox.Text = s.Hotkeys.Identify;
            AutoHotkeyBox.Text = s.Hotkeys.ToggleAuto;
            IdentifyHotkeyBox.IsEnabled = AutoHotkeyBox.IsEnabled = s.Hotkeys.Enabled;

            StartWithWindowsSwitch.IsChecked = s.General.StartWithWindows;
            StartMinimizedSwitch.IsChecked = s.General.StartMinimized;
            StartMinimizedSwitch.IsEnabled = s.General.StartWithWindows;
            CloseToTraySwitch.IsChecked = s.General.CloseToTray;
            AutoUpdateSwitch.IsChecked = s.Updates.AutoCheck;
            var pl = s.Player;
            LoadSourceSettings(s);
            AutoplaySwitch.IsChecked = pl.Autoplay;
            CrossfadeSwitch.IsChecked = pl.Crossfade;
            CrossfadeSlider.Value = pl.CrossfadeSeconds;
            CrossfadeText.Text = Loc.F("settings.seconds", pl.CrossfadeSeconds);
            CrossfadeRow.IsEnabled = pl.Crossfade;
            CrossfadeRow.Opacity = pl.Crossfade ? 1 : 0.5;
            FadeSkipSwitch.IsChecked = pl.FadeOnSkip;
            DjSwitch.IsChecked = pl.DjTransitions;
            DjSwitch.IsEnabled = pl.Crossfade;
            GaplessSwitch.IsChecked = pl.Gapless;
            SpeedSwitch.IsChecked = pl.SpeedControl;
            ExpVolumeSwitch.IsChecked = pl.ExponentialVolume;
            WheelStepCombo.SelectedItem = WheelStepCombo.Items.Cast<ComboBoxItem>()
                .OrderBy(i => Math.Abs(double.Parse((string)i.Tag, System.Globalization.CultureInfo.InvariantCulture) - pl.VolumeWheelStep)).First();
            if (KeyBox.Password != s.Player.YouTubeApiKey) KeyBox.Password = s.Player.YouTubeApiKey;
            LoadConcerts(s.Concerts);
            UpdateKeyStatus(s.Player.YouTubeApiKey);
        }
        finally
        {
            _loading = false;
        }
    }

    // ===== Lecture complète =====

    // ===== Source et qualité =====

    private bool _sourceBuilt;

    private void LoadSourceSettings(AppSettings s)
    {
        var pl = s.Player;
        if (!_sourceBuilt)
        {
            _sourceBuilt = true;
            PlayOutputCombo.Items.Add(new ComboBoxItem { Content = Loc.T("settings.output_default"), Tag = "" });
            foreach (var (id, name) in LocalAudioEngine.Devices()) PlayOutputCombo.Items.Add(new ComboBoxItem { Content = name, Tag = id });
            foreach (var eq in EqPreset.All) EqCombo.Items.Add(new ComboBoxItem { Content = Loc.T("eq." + eq), Tag = eq, ToolTip = Loc.T("eq." + eq + "_tip") });
            foreach (var p in Core.Lyrics.LyricsService.Providers.All)
                LyricsSourceCombo.Items.Add(new ComboBoxItem { Content = Loc.T("lyrics.provider_" + p), Tag = p, ToolTip = Loc.T("lyrics.provider_" + p + "_tip") });
            foreach (var mode in LyricsSettings.ExtraModes)
                LyricsExtrasCombo.Items.Add(new ComboBoxItem { Content = Loc.T("lyrics.extras_" + mode), Tag = mode });
            var local = App.Current.Services.GetRequiredService<Core.Local.LocalMusicLibrary>();
            local.Changed += (_, _) => Dispatcher.BeginInvoke(UpdateLocalCount);
        }
        SourceYouTube.IsChecked = pl.Source != "deezer";
        SourceDeezer.IsChecked = pl.Source == "deezer";
        LocalSwitch.IsChecked = pl.UseLocalFiles;
        YtDlpSwitch.IsChecked = pl.UseYtDlp;
        UpdateYtDlpStatus();
        PrecacheSwitch.IsChecked = pl.Precache;
        SoundCloudSwitch.IsChecked = pl.SoundCloud;
        SaveShazamsSwitch.IsChecked = pl.SaveShazams;
        OpenInAppsSwitch.IsChecked = _settings.GetSettings().General.OpenInApps;
        var apps = new List<string>();
        if (Shell.HasHandler("spotify")) apps.Add("Spotify");
        if (Shell.HasHandler("deezer")) apps.Add("Deezer");
        if (Shell.HasAppleMusic) apps.Add("Apple Music");
        if (Shell.HasCider) apps.Add("Cider");
        OpenInAppsHint.Text = apps.Count > 0 ? Loc.F("settings.open_in_apps_found", string.Join(", ", apps)) : Loc.T("settings.open_in_apps_none");
        Select(CacheSizeCombo, pl.CacheMaxMb.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (CacheSizeCombo.SelectedItem == null || (string)((ComboBoxItem)CacheSizeCombo.SelectedItem).Tag != pl.CacheMaxMb.ToString(System.Globalization.CultureInfo.InvariantCulture))
            CacheSizeCombo.SelectedIndex = 2;
        UpdateStreamRows(pl);
        UpdateCacheStatus();
        NormalizeSwitch.IsChecked = pl.Normalize;
        ResumeSwitch.IsChecked = pl.ResumeOnStart;
        DiscordSwitch.IsChecked = s.General.DiscordStatus;
        Select(PlayOutputCombo, pl.OutputDevice);
        Select(EqCombo, pl.Equalizer);
        BuildEqSliders(pl);
        Select(LyricsSourceCombo, s.Lyrics.Provider);
        Select(LyricsExtrasCombo, s.Lyrics.Extras);
        WordByWordSwitch.IsChecked = s.Lyrics.WordByWord;
        FoldersText.Text = string.Join("\n", App.MusicFolders(pl));
        FoldersRow.IsEnabled = pl.UseLocalFiles;
        FoldersRow.Opacity = pl.UseLocalFiles ? 1 : 0.5;
        UpdateLocalCount();
        UpdateGuide();
    }

    /// <summary>Pre-download and SoundCloud only make sense with yt-dlp on.</summary>
    private void UpdateStreamRows(PlayerSettings pl)
    {
        foreach (var e in new FrameworkElement[] { PrecacheSwitch, SoundCloudSwitch })
        {
            e.IsEnabled = pl.UseYtDlp;
            e.Opacity = pl.UseYtDlp ? 1 : 0.5;
        }
        CacheRow.IsEnabled = pl.UseYtDlp && pl.Precache;
        CacheRow.Opacity = CacheRow.IsEnabled ? 1 : 0.5;
    }

    private bool _cacheHooked;

    private void UpdateCacheStatus()
    {
        var cache = App.Current.Services.GetRequiredService<Core.Video.AudioCacheService>();
        if (!_cacheHooked)
        {
            _cacheHooked = true;
            cache.Changed += (_, _) => Dispatcher.BeginInvoke(UpdateCacheStatus);
        }
        CacheStatus.Text = Loc.F("settings.cache_status", cache.Count, Math.Round(cache.TotalBytes / (1024.0 * 1024), 0));
    }

    /// <summary>"Cider" or "Apple Music": the app Windows opens Apple Music links with.</summary>
    public static string MusicAppName()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"music\shell\open\command");
            return (key?.GetValue(null) as string)?.Contains("Cider", StringComparison.OrdinalIgnoreCase) == true ? "Cider" : "Apple Music";
        }
        catch { return "Apple Music"; }
    }

    private async void SaveAll_Click(object sender, RoutedEventArgs e)
    {
        var all = await _library.GetAllAsync();
        App.Current.Services.GetRequiredService<MusicDownloadService>().SaveMany(all);
        ShowSaved(Loc.F("settings.save_all_started", all.Count));
    }

    private void OpenMusicFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(MusicDownloadService.Folder);
        try { Process.Start(new ProcessStartInfo(MusicDownloadService.Folder) { UseShellExecute = true }); } catch { }
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        App.Current.Services.GetRequiredService<Core.Video.AudioCacheService>().Clear();
        UpdateCacheStatus();
        ShowSaved(Loc.T("settings.cache_cleared"));
    }

    private void UpdateYtDlpStatus()
    {
        var y = App.Current.Services.GetRequiredService<Core.Video.YtDlpService>();
        YtDlpStatus.Text = y.IsInstalled ? Loc.F("settings.ytdlp_ready", Math.Max(1, y.DiskBytes / (1024 * 1024))) : Loc.T("settings.ytdlp_not_yet");
    }

    private async Task PrepareYtDlpNowAsync()
    {
        YtDlpStatus.Text = Loc.T("settings.ytdlp_downloading");
        await App.Current.Services.GetRequiredService<Core.Video.YtDlpService>().EnsureAsync();
        UpdateYtDlpStatus();
    }

    private static void Select(ComboBox combo, string tag) =>
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, tag)) ?? combo.Items.Cast<ComboBoxItem>().FirstOrDefault();

    private void UpdateLocalCount()
    {
        var local = App.Current.Services.GetRequiredService<Core.Local.LocalMusicLibrary>();
        LocalCountText.Text = local.IsScanning ? Loc.T("settings.scanning") : Loc.F("settings.local_count", local.Count);
        UpdateGuide();
    }

    /// <summary>Recommends the best way to listen with what the user has.</summary>
    private void UpdateGuide()
    {
        var pl = _settings.GetSettings().Player;
        int files = pl.UseLocalFiles ? App.Current.Services.GetRequiredService<Core.Local.LocalMusicLibrary>().Count : 0;
        var lines = new List<string>
        {
            files > 0 ? Loc.F("settings.guide_files_yes", files) : Loc.T("settings.guide_files_no"),
            Loc.T(pl.Source == "deezer" ? "settings.guide_deezer" : "settings.guide_youtube"),
            Loc.T("settings.guide_spatial_text"),
        };
        GuideText.Text = "• " + string.Join("\n• ", lines);
    }

    private void Spatial_Click(object sender, RoutedEventArgs e) => OpenWindowsSettings("ms-settings:sound");
    private void AppOutput_Click(object sender, RoutedEventArgs e) => OpenWindowsSettings("ms-settings:apps-volume");
    private void DeezerLogin_Click(object sender, RoutedEventArgs e) => DeezerLoginWindow.Open();

    private static void OpenWindowsSettings(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("settings.add_folder"), Multiselect = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var pl = _settings.GetSettings().Player;
        if (pl.MusicFolders.Count == 0) pl.MusicFolders.AddRange(App.MusicFolders(pl));
        foreach (var f in dialog.FolderNames)
            if (!pl.MusicFolders.Contains(f, StringComparer.OrdinalIgnoreCase)) pl.MusicFolders.Add(f);
        _settings.Save();
        FoldersText.Text = string.Join("\n", App.MusicFolders(pl));
        Rescan();
    }

    private void Rescan_Click(object sender, RoutedEventArgs e) => Rescan();

    private void Rescan()
    {
        LocalCountText.Text = Loc.T("settings.scanning");
        _ = App.Current.ScanMusicAsync(TimeSpan.Zero);
    }

    private void Player_Click(object sender, RoutedEventArgs e) => SavePlayer();
    private void Player_Changed(object sender, SelectionChangedEventArgs e) => SavePlayer();

    private void Crossfade_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        CrossfadeText.Text = Loc.F("settings.seconds", Math.Round(e.NewValue));
        SavePlayer();
    }

    private void SavePlayer()
    {
        if (_loading || !IsLoaded) return;
        var s = _settings.GetSettings();
        var pl = s.Player;
        bool curveChanged = pl.ExponentialVolume != (ExpVolumeSwitch.IsChecked == true);
        pl.Autoplay = AutoplaySwitch.IsChecked == true;
        pl.Crossfade = CrossfadeSwitch.IsChecked == true;
        pl.CrossfadeSeconds = Math.Round(CrossfadeSlider.Value);
        pl.FadeOnSkip = FadeSkipSwitch.IsChecked == true;
        pl.DjTransitions = DjSwitch.IsChecked == true;
        DjSwitch.IsEnabled = pl.Crossfade;
        pl.Gapless = GaplessSwitch.IsChecked == true;
        pl.SpeedControl = SpeedSwitch.IsChecked == true;
        pl.ExponentialVolume = ExpVolumeSwitch.IsChecked == true;
        if (WheelStepCombo.SelectedItem is ComboBoxItem { Tag: string step })
            pl.VolumeWheelStep = double.Parse(step, System.Globalization.CultureInfo.InvariantCulture);
        bool localWasOn = pl.UseLocalFiles;
        bool ytWasOn = pl.UseYtDlp;
        pl.UseYtDlp = YtDlpSwitch.IsChecked == true;
        if (pl.UseYtDlp && !ytWasOn) _ = PrepareYtDlpNowAsync();
        pl.Precache = PrecacheSwitch.IsChecked == true;
        pl.SoundCloud = SoundCloudSwitch.IsChecked == true;
        bool saveWasOn = pl.SaveShazams;
        pl.SaveShazams = SaveShazamsSwitch.IsChecked == true;
        s.General.OpenInApps = OpenInAppsSwitch.IsChecked == true;
        if (pl.SaveShazams && !saveWasOn) _ = App.Current.SaveRecentShazamsAsync();
        int oldMax = pl.CacheMaxMb;
        if (CacheSizeCombo.SelectedItem is ComboBoxItem { Tag: string mb }) pl.CacheMaxMb = int.Parse(mb, System.Globalization.CultureInfo.InvariantCulture);
        UpdateStreamRows(pl);
        if (pl.CacheMaxMb < oldMax) App.Current.Services.GetRequiredService<Core.Video.AudioCacheService>().Trim();
        pl.Source = "youtube"; // no sign-in needed: YouTube plays full songs
        pl.UseLocalFiles = LocalSwitch.IsChecked == true;
        pl.Normalize = NormalizeSwitch.IsChecked == true;
        pl.ResumeOnStart = ResumeSwitch.IsChecked == true;
        s.General.DiscordStatus = DiscordSwitch.IsChecked == true;
        if (PlayOutputCombo.SelectedItem is ComboBoxItem { Tag: string dev }) pl.OutputDevice = dev;
        if (EqCombo.SelectedItem is ComboBoxItem { Tag: string eq }) pl.Equalizer = eq;
        EqPanel.Visibility = pl.Equalizer == EqPreset.Custom ? Visibility.Visible : Visibility.Collapsed;
        if (LyricsSourceCombo.SelectedItem is ComboBoxItem { Tag: string ly }) s.Lyrics.Provider = ly;
        if (LyricsExtrasCombo.SelectedItem is ComboBoxItem { Tag: string ex }) s.Lyrics.Extras = ex;
        s.Lyrics.WordByWord = WordByWordSwitch.IsChecked == true;
        FoldersRow.IsEnabled = pl.UseLocalFiles;
        FoldersRow.Opacity = pl.UseLocalFiles ? 1 : 0.5;
        if (pl.UseLocalFiles && !localWasOn) _ = App.Current.ScanMusicAsync(TimeSpan.Zero);
        UpdateGuide();
        CrossfadeRow.IsEnabled = pl.Crossfade;
        CrossfadeRow.Opacity = pl.Crossfade ? 1 : 0.5;
        _settings.Save();
        if (curveChanged) App.Current.Services.GetRequiredService<Services.PreviewPlayer>().ReapplyVolume();
        if (!pl.SpeedControl) App.Current.Services.GetRequiredService<Services.PlayerService>().SetSpeed(1);
        ShowSaved(Loc.T("settings.saved"));
    }

    private void UpdateKeyStatus(string key)
    {
        bool ok = Core.Video.YouTubeVideoService.IsPlausibleKey(key);
        KeyStatus.Text = Loc.T(string.IsNullOrWhiteSpace(key) ? "settings.key_none" : ok ? "settings.key_ok" : "settings.key_bad");
        KeyStatus.Foreground = (System.Windows.Media.Brush)FindResource(string.IsNullOrWhiteSpace(key) ? "MistBrush" : ok ? "WaveBrush" : "SignalBrush");
    }

    /// <summary>Opens the playback settings (from the player).</summary>
    public void FocusPlayback()
    {
        SelectCategory("playback");
        SettingsScroll.ScrollToTop();
    }

    // ===== Sous-catégories =====

    private static readonly (string Key, string Icon)[] Categories =
    {
        ("general", "IconGearSix"), ("recognition", "IconWaveform"), ("playback", "IconPlayFill"), ("files", "IconDownload"),
        ("widget", "IconAppWindow"),
        ("notifications", "IconBell"), ("privacy", "IconShieldCheck"), ("about", "IconInfo"),
    };

    private readonly Dictionary<UIElement, string> _sectionOf = new();
    private readonly Dictionary<string, RadioButton> _tabs = new();
    private string _category = "general";

    /// <summary>
    /// Gives every element of the page its category and builds the tab bar. Each section title names its
    /// category in its Tag (XAML), so sections can be added or moved without renumbering anything.
    /// </summary>
    private void BuildCategories()
    {
        string? category = null;
        foreach (UIElement child in SectionsPanel.Children)
        {
            if (child is TextBlock { Style: { } st } title && st == (Style)FindResource("SectionTitle"))
            {
                // A title without a Tag stays with the section above it rather than breaking the page.
                System.Diagnostics.Debug.Assert(title.Tag is string, $"Settings section \"{title.Text}\" has no category in its Tag.");
                category = title.Tag as string ?? category ?? "general";
            }
            if (category != null) _sectionOf[child] = category;
        }
        foreach (var (key, icon) in Categories)
        {
            var tab = new RadioButton
            {
                Style = (Style)FindResource("NavItem"), GroupName = "settingscat", Tag = TryFindResource(icon) as Geometry,
                Content = Loc.T("settings.cat_" + key), FontSize = 13.5,
            };
            System.Windows.Automation.AutomationProperties.SetName(tab, Loc.T("settings.cat_" + key));
            tab.Checked += (_, _) => SelectCategory(key);
            _tabs[key] = tab;
            CategoryBar.Children.Add(tab);
        }
        SizeChanged += (_, e) => { if (e.WidthChanged) UpdateCategoryPane(); };
        UpdateCategoryPane();
        SplitRows(SectionsPanel);
        SectionsPanel.SizeChanged += (_, e) => { if (e.WidthChanged) FitFields(); };
        SelectCategory(_category);
    }

    private readonly Dictionary<TextBlock, Thickness> _titleMargin = new();
    private readonly List<(FrameworkElement Field, double Width)> _fields = new();

    /// <summary>
    /// Puts each row's control in its own column, so a long label wraps instead of running under it
    /// now that the categories take the left of the page.
    /// </summary>
    private void SplitRows(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is Grid { ColumnDefinitions.Count: 0 } row && row.Style == (Style)FindResource("Row"))
            {
                var field = row.Children.OfType<FrameworkElement>().LastOrDefault(c => c.HorizontalAlignment == HorizontalAlignment.Right);
                if (field != null && row.Children.Count > 1)
                {
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(field, 1);
                    if (double.IsFinite(field.Width)) _fields.Add((field, field.Width));
                }
            }
            SplitRows(child);
        }
    }

    /// <summary>Fields give up some width on a narrow page, never below three quarters of their size.</summary>
    private void FitFields()
    {
        double row = SectionsPanel.ActualWidth - 44; // the panels' padding
        if (row <= 0) return;
        foreach (var (field, width) in _fields) field.Width = Math.Min(width, Math.Max(width * 0.75, row * 0.55));
    }

    /// <summary>On a narrow window the category list keeps only its icons, so the settings keep their room.</summary>
    private void UpdateCategoryPane()
    {
        bool compact = ActualWidth > 0 && ActualWidth < 720;
        CategoryPane.Width = compact ? 70 : 210;
        SearchArea.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (compact && SearchBox.Text.Length > 0) SearchBox.Text = "";
        foreach (var (key, tab) in _tabs)
        {
            tab.Content = compact ? null : new TextBlock { Text = Loc.T("settings.cat_" + key), TextWrapping = TextWrapping.Wrap };
            tab.ToolTip = compact ? Loc.T("settings.cat_" + key) : null;
        }
    }

    public void SelectCategory(string key)
    {
        if (_searching) { _category = key; SearchBox.Text = ""; return; } // clearing the search shows the category
        if (!_tabs.ContainsKey(key)) key = "general";
        _category = key;
        if (_tabs[key].IsChecked != true) _tabs[key].IsChecked = true;
        foreach (var (el, cat) in _sectionOf) el.Visibility = cat == key ? Visibility.Visible : Visibility.Collapsed;
        FixFirstTitle();
        SettingsScroll.ScrollToTop();
    }

    /// <summary>The first visible title must not keep the big gap meant to separate sections.</summary>
    private void FixFirstTitle()
    {
        bool first = true;
        foreach (var el in _sectionOf.Keys)
        {
            if (el is not TextBlock { Style: { } st } title || st != (Style)FindResource("SectionTitle")) continue;
            if (!_titleMargin.TryGetValue(title, out var m)) _titleMargin[title] = m = title.Margin;
            if (title.Visibility != Visibility.Visible) continue;
            title.Margin = first ? new Thickness(m.Left, 0, m.Right, m.Bottom) : m;
            first = false;
        }
    }

    // ===== Recherche dans les réglages =====

    private bool _searching;
    /// <summary>Visibility of every row before the search, so rows hidden on purpose (unused source...) stay hidden.</summary>
    private readonly Dictionary<UIElement, Visibility> _rowVisibility = new();

    private void Search_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Text = ""; e.Handled = true; }
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        var words = Normalize(SearchBox.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) { EndSearch(); return; }
        if (!_searching)
        {
            _searching = true;
            foreach (var row in Rows()) _rowVisibility[row] = row.Visibility;
            foreach (var tab in _tabs.Values) tab.IsChecked = false;
        }

        bool any = false;
        TextBlock? title = null;
        bool titleMatches = false, sectionMatches = false;
        foreach (UIElement el in SectionsPanel.Children)
        {
            if (!_sectionOf.ContainsKey(el)) continue;
            if (el is TextBlock t && t.Tag is string)
            {
                title = t;
                titleMatches = Matches(t.Text, words);
                sectionMatches = false;
                t.Visibility = Visibility.Collapsed;
                continue;
            }
            // The panel of the section: keep the rows that match (all of them when the title matches).
            foreach (var row in RowsOf(el))
            {
                if (_rowVisibility[row] != Visibility.Visible) continue; // hidden on purpose: never shown by a search
                bool shown = titleMatches || Matches(TextOf(row), words);
                row.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                sectionMatches |= shown;
            }
            el.Visibility = sectionMatches ? Visibility.Visible : Visibility.Collapsed;
            if (title != null && sectionMatches) title.Visibility = Visibility.Visible;
            any |= sectionMatches;
        }
        SearchEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        FixFirstTitle();
        SettingsScroll.ScrollToTop();
    }

    private void EndSearch()
    {
        if (!_searching) return;
        _searching = false;
        foreach (var (row, vis) in _rowVisibility)
            if (vis == Visibility.Visible) row.Visibility = Visibility.Visible; // only undo what the search hid
        _rowVisibility.Clear();
        SearchEmpty.Visibility = Visibility.Collapsed;
        SelectCategory(_category);
    }

    private IEnumerable<UIElement> Rows() =>
        SectionsPanel.Children.OfType<UIElement>().Where(el => _sectionOf.ContainsKey(el) && el is not TextBlock).SelectMany(RowsOf);

    /// <summary>The rows of a section panel: the children of its stack, or its whole content when it is laid out otherwise.</summary>
    private static IEnumerable<UIElement> RowsOf(UIElement panel) => panel switch
    {
        Border { Child: StackPanel stack } => stack.Children.OfType<UIElement>(),
        Border { Child: UIElement content } => new[] { content },
        _ => Enumerable.Empty<UIElement>(),
    };

    /// <summary>Every text a row shows: labels, hints, button and choice captions.</summary>
    private static string TextOf(DependencyObject root)
    {
        var sb = new System.Text.StringBuilder();
        void Walk(object node)
        {
            switch (node)
            {
                case TextBlock tb: sb.Append(tb.Text).Append(' '); break;
                case ContentControl { Content: string text }: sb.Append(text).Append(' '); break;
            }
            if (node is DependencyObject d)
                foreach (var child in LogicalTreeHelper.GetChildren(d)) Walk(child);
        }
        Walk(root);
        return sb.ToString();
    }

    private static bool Matches(string text, string[] words)
    {
        var t = Normalize(text);
        return words.All(t.Contains);
    }

    /// <summary>Lower case, without accents, so "reglage" finds "Réglage".</summary>
    private static string Normalize(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var c in text.Normalize(System.Text.NormalizationForm.FormD))
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private void Key_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        var key = KeyBox.Password.Trim();
        UpdateKeyStatus(key);
        var s = _settings.GetSettings();
        if (s.Player.YouTubeApiKey == key) return;
        s.Player.YouTubeApiKey = key;
        _settings.Save();
        if (Core.Video.YouTubeVideoService.IsPlausibleKey(key)) ShowSaved(Loc.T("settings.key_saved"));
    }

    // ===== Concerts =====

    private void LoadConcerts(ConcertSettings c)
    {
        ConcertCityBox.Text = c.City;
        if (ConcertKeyBox.Password != c.TicketmasterKey) ConcertKeyBox.Password = c.TicketmasterKey;
        UpdateConcertKeyStatus(c.TicketmasterKey);
        var home = Core.Catalog.ChartsService.HomeCountry();
        var codes = Core.Catalog.ChartsService.Countries.Contains(home) ? Core.Catalog.ChartsService.Countries
            : Core.Catalog.ChartsService.Countries.Prepend(home).ToArray();
        string Name(string code) { try { return new System.Globalization.RegionInfo(code).DisplayName; } catch (ArgumentException) { return code; } }
        var items = codes.Select(code => new ComboBoxItem { Content = Name(code), Tag = code })
                         .OrderBy(i => (string)i.Tag == home ? 0 : 1).ThenBy(i => (string)i.Content, StringComparer.CurrentCultureIgnoreCase).ToList();
        ConcertCountryCombo.ItemsSource = items;
        ConcertCountryCombo.SelectedItem = items.FirstOrDefault(i => (string)i.Tag == (c.Country.Length == 2 ? c.Country : home)) ?? items[0];
    }

    private void Concerts_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        var c = _settings.GetSettings().Concerts;
        var city = ConcertCityBox.Text.Trim();
        var country = (ConcertCountryCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        if (country == Core.Catalog.ChartsService.HomeCountry()) country = "";
        if (c.City == city && c.Country == country) return;
        c.City = city;
        c.Country = country;
        _settings.Save();
        ShowSaved(Loc.T("settings.saved"));
    }

    private void ConcertKey_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        var key = ConcertKeyBox.Password.Trim();
        UpdateConcertKeyStatus(key);
        var c = _settings.GetSettings().Concerts;
        if (c.TicketmasterKey == key) return;
        c.TicketmasterKey = key;
        _settings.Save();
        if (Core.Catalog.ConcertService.IsPlausibleKey(key)) ShowSaved(Loc.T("settings.key_saved"));
    }

    private void UpdateConcertKeyStatus(string key) =>
        ConcertKeyStatus.Text = Loc.T(key.Length == 0 ? "concerts.key_none" : Core.Catalog.ConcertService.IsPlausibleKey(key) ? "concerts.key_ok" : "concerts.key_bad");

    private void OpenTicketmaster_Click(object sender, RoutedEventArgs e) => Shell.Open("https://developer.ticketmaster.com/");

    /// <summary>Shows the concerts settings (from the Search page or an artist page).</summary>
    public void FocusConcerts()
    {
        SelectCategory("general");
        // At the top of the page (BringIntoView would leave the title at the very bottom).
        Dispatcher.BeginInvoke(() => SettingsScroll.ScrollToVerticalOffset(
            SettingsScroll.VerticalOffset + ConcertsTitle.TranslatePoint(new Point(), SettingsScroll).Y), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OpenConsole_Click(object sender, RoutedEventArgs e) =>
        Shell.Open("https://console.cloud.google.com/apis/library/youtube.googleapis.com");

    private string CurrentSource =>
        SourceMic.IsChecked == true ? AudioSource.Mic : SourceBoth.IsChecked == true ? AudioSource.Both : AudioSource.Pc;

    private void UpdateSourceRows(string source)
    {
        OutputRow.Visibility = source == AudioSource.Mic ? Visibility.Collapsed : Visibility.Visible;
        MicRow.Visibility = source == AudioSource.Pc ? Visibility.Collapsed : Visibility.Visible;
    }

    // ===== Enregistrement automatique =====

    private void Any_Changed(object sender, SelectionChangedEventArgs e) => SaveAll();
    private void Any_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, DesktopLyricsSwitch) && DesktopLyricsSwitch.IsChecked == true) LyricsSwitch.IsChecked = true; // desktop lyrics need lyrics
        SaveAll();
    }

    private void Source_Click(object sender, RoutedEventArgs e)
    {
        UpdateSourceRows(CurrentSource);
        SaveAll();
    }

    private void SaveAll()
    {
        if (_loading || !IsLoaded) return;
        var s = _settings.GetSettings();

        s.Audio.Source = CurrentSource;
        if (OutputCombo.SelectedItem is AudioDevice output) s.Audio.OutputDeviceId = output.Id;
        if (MicCombo.SelectedItem is AudioDevice mic) s.Audio.MicDeviceId = mic.Id;
        s.Audio.CaptureDurationMs = SelectedValue(ListenCombo, 12000);
        s.AutoShazam.CaptureDurationMs = s.Audio.CaptureDurationMs;
        s.AutoShazam.IntervalMs = SelectedValue(IntervalCombo, 30000);
        s.AutoShazam.DuplicateWindowMinutes = SelectedValue(DuplicateCombo, 15);
        s.AutoShazam.AutoStart = AutoStartSwitch.IsChecked == true;
        s.General.ButtonEffect = EffectPulse.IsChecked == true ? ButtonEffect.Pulse
            : EffectWaves.IsChecked == true ? ButtonEffect.Waves
            : EffectParticles.IsChecked == true ? ButtonEffect.Particles
            : EffectNeon.IsChecked == true ? ButtonEffect.Neon
            : EffectOff.IsChecked == true ? ButtonEffect.Off : ButtonEffect.Aura;

        s.Notifications.Style = NotifyWindows.IsChecked == true ? NotificationStyle.Windows
            : NotifyNone.IsChecked == true ? NotificationStyle.None : NotificationStyle.Popup;
        s.Notifications.Enabled = s.Notifications.Style != NotificationStyle.None;
        s.Notifications.Sound = NotifySoundSwitch.IsChecked == true;
        NotifySoundSwitch.IsEnabled = s.Notifications.Style == NotificationStyle.Windows;
        s.Notifications.AutoOnly = AutoOnlySwitch.IsChecked == true;
        s.Notifications.NewReleases = NewReleasesSwitch.IsChecked == true;
        AutoOnlySwitch.IsEnabled = s.Notifications.Enabled;
        s.Widget.ShowLyrics = WidgetLyricsSwitch.IsChecked == true;
        s.Widget.LyricLines = SelectedValue(WidgetLinesCombo, 2);
        if (LyricsSizeCombo.SelectedItem is ComboBoxItem { Tag: string size }) s.Lyrics.Size = size;
        if (LyricsAlignCombo.SelectedItem is ComboBoxItem { Tag: string align }) s.Lyrics.Align = align;
        s.Lyrics.Enabled = LyricsSwitch.IsChecked == true;
        s.Lyrics.Desktop = DesktopLyricsSwitch.IsChecked == true;

        s.Hotkeys.Enabled = HotkeysSwitch.IsChecked == true;
        IdentifyHotkeyBox.IsEnabled = AutoHotkeyBox.IsEnabled = s.Hotkeys.Enabled;

        bool startWithWindows = StartWithWindowsSwitch.IsChecked == true;
        if (startWithWindows != s.General.StartWithWindows || startWithWindows != StartupService.IsEnabled())
        {
            try { StartupService.Apply(startWithWindows); }
            catch (Exception ex) { MessageBox.Show(Window.GetWindow(this)!, Loc.F("settings.startup_failed", ex.Message)); }
        }
        s.General.StartWithWindows = startWithWindows;
        StartMinimizedSwitch.IsEnabled = startWithWindows;
        s.General.StartMinimized = StartMinimizedSwitch.IsChecked == true;
        s.General.CloseToTray = CloseToTraySwitch.IsChecked == true;
        s.Updates.AutoCheck = AutoUpdateSwitch.IsChecked == true;

        ShowSaved(Loc.T("settings.saved"));
        _settings.Save();
    }

    private void ShowSaved(string text)
    {
        SavedText.Text = text;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1800))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2400))));
        SavedText.BeginAnimation(OpacityProperty, fade);
    }

    // ===== Raccourcis =====

    private void Hotkey_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var box = (TextBox)sender;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = true;

        if (key is Key.Tab) { e.Handled = false; return; }
        if (key is Key.Escape) { Keyboard.ClearFocus(); return; }

        var gesture = HotkeyService.FormatGesture(Keyboard.Modifiers, key);
        if (gesture == null)
        {
            HotkeyError.Text = Loc.T("settings.hotkey_modifier");
            HotkeyError.Visibility = Visibility.Visible;
            return;
        }

        var other = box == IdentifyHotkeyBox ? AutoHotkeyBox.Text : IdentifyHotkeyBox.Text;
        if (string.Equals(other, gesture, StringComparison.OrdinalIgnoreCase))
        {
            HotkeyError.Text = Loc.T("settings.hotkey_taken");
            HotkeyError.Visibility = Visibility.Visible;
            return;
        }

        HotkeyError.Visibility = Visibility.Collapsed;
        box.Text = gesture;
        var s = _settings.GetSettings();
        if (box == IdentifyHotkeyBox) s.Hotkeys.Identify = gesture; else s.Hotkeys.ToggleAuto = gesture;
        ShowSaved(Loc.T("settings.saved"));
        _settings.Save();
    }

    // ===== Test du son =====

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_testing) return;
        _testing = true;
        TestButton.IsEnabled = false;
        var ids = new List<string>();
        if (CurrentSource != AudioSource.Mic) ids.Add((OutputCombo.SelectedItem as AudioDevice)?.Id ?? AudioDevice.DefaultId);
        if (CurrentSource != AudioSource.Pc) ids.Add((MicCombo.SelectedItem as AudioDevice)?.Id ?? AudioDevice.DefaultMicId);

        var sessions = new List<ICaptureSession>();
        var peaks = new Dictionary<ICaptureSession, float>();
        try
        {
            foreach (var id in ids)
            {
                try { sessions.Add(await Task.Run(() => _capture.StartSession(id))); }
                catch (AudioCaptureException ex) { TestHint.Text = ex.Message; }
            }
            if (sessions.Count == 0) return;

            TestHint.Text = Loc.F("settings.test_listening", string.Join(Loc.T("core.and"), sessions.Select(s => $"« {s.DeviceName} »")));
            var end = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < end)
            {
                foreach (var session in sessions)
                    peaks[session] = Math.Max(peaks.GetValueOrDefault(session), session.Level);
                var level = sessions.Max(x => x.Level);
                LevelBar.Width = 180 * Math.Min(1.0, Math.Sqrt(level) * 1.8);
                await Task.Delay(50);
            }

            var silent = sessions.Where(x => peaks.GetValueOrDefault(x) <= 0.002f).Select(x => x.DeviceName).ToList();
            TestHint.Text = silent.Count == 0
                ? Loc.T("settings.test_ok")
                : Loc.F("settings.test_silent", string.Join(Loc.T("core.and"), silent));
        }
        finally
        {
            foreach (var session in sessions) session.Dispose();
            LevelBar.Width = 0;
            TestButton.IsEnabled = true;
            _testing = false;
        }
    }

    // ===== Langue =====

    private void BuildLanguages()
    {
        foreach (var (code, name) in Loc.Languages)
            LanguageCombo.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        LanguageCombo.SelectedItem = LanguageCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == Loc.Instance.Code);
        LanguageCombo.SelectionChanged += (_, _) =>
        {
            if (LanguageCombo.SelectedItem is not ComboBoxItem { Tag: string code } || code == Loc.Instance.Code) return;
            _settings.GetSettings().General.Language = code;
            _settings.Save();
            App.Current.ApplyLanguage(code);
        };
    }

    // ===== À propos =====


    private static string AppVersion()
    {
        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        return v == null ? "2.0" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    // ===== Easter egg : 7 clics sur le logo =====

    private int _logoClicks;
    private DateTime _lastLogoClick;

    /// <summary>Seven quick clicks on the About logo toggle the multicolour mode.</summary>
    private void AboutLogo_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var now = DateTime.UtcNow;
        _logoClicks = now - _lastLogoClick < TimeSpan.FromSeconds(1.2) ? _logoClicks + 1 : 1;
        _lastLogoClick = now;

        // A little bounce on every click, growing as you get closer.
        var bounce = new System.Windows.Media.Animation.DoubleAnimation(1 + 0.05 * Math.Min(_logoClicks, 6), 1, TimeSpan.FromMilliseconds(260))
            { EasingFunction = new System.Windows.Media.Animation.BackEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
        AboutBadgeScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, bounce);
        AboutBadgeScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, bounce);
        if (_logoClicks is >= 4 and < 7) ShowSaved(Loc.F("easter.hint", 7 - _logoClicks));
        if (_logoClicks < 7) return;

        _logoClicks = 0;
        var g = _settings.GetSettings().General;
        g.RainbowMode = !g.RainbowMode;
        ThemeService.SetRainbow(g.RainbowMode);
        _settings.Save();
        AboutBadgeSpin.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 720, TimeSpan.FromMilliseconds(900))
            { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
        ShowSaved(Loc.T(g.RainbowMode ? "easter.on" : "easter.off"));
    }

    private void GitHub_Click(object sender, RoutedEventArgs e) => Infrastructure.Shell.Open(Infrastructure.Shell.RepositoryUrl);

    private void Donate_Click(object sender, RoutedEventArgs e) => Infrastructure.Shell.Open(Infrastructure.Shell.DonateUrl);

    private void Share_Click(object sender, RoutedEventArgs e)
    {
        if (Infrastructure.Shell.ShareApp()) ShowSaved(Loc.T("detail.copied"));
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = Loc.T("update.checking");
        try
        {
            var result = await _updates.CheckAsync(manual: true);
            UpdateStatusText.Text = result.Status switch
            {
                UpdateCheckStatus.Available => Loc.F("update.available", result.Release!.DisplayVersion),
                UpdateCheckStatus.Failed => result.Message,
                _ => Loc.F("update.up_to_date", UpdateService.CurrentVersion.ToString(3))
            };
            if (result is { Status: UpdateCheckStatus.Available, Release: { } release })
                (Window.GetWindow(this) as MainWindow)?.ShowUpdate(release);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void Licenses_Click(object sender, RoutedEventArgs e) => Infrastructure.Shell.Open(Infrastructure.Shell.RepositoryUrl + "#licences");

    // ===== Données =====

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.GetDirectoryName(_settings.SettingsPath)!;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var log = Path.Combine(FileLogger<SettingsView>.LogDirectory, "shazim.log");
        if (File.Exists(log)) Process.Start(new ProcessStartInfo(log) { UseShellExecute = true });
        else OpenData_Click(sender, e);
    }

    private async void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(Window.GetWindow(this)!,
            Loc.T("settings.clear_confirm"),
            Loc.T("settings.effacer_l_historique_d_ecoute"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        await _library.ClearHistoryAsync();
        ShowSaved(Loc.T("settings.history_cleared"));
    }
    // ===== Custom equaliser =====

    private readonly List<(Slider Slider, TextBlock Value)> _eqSliders = new();
    private System.Windows.Threading.DispatcherTimer? _eqSave;

    /// <summary>Ten vertical sliders (32 Hz … 16 kHz, ±12 dB); the sound changes as they move.</summary>
    private void BuildEqSliders(PlayerSettings pl)
    {
        EqPanel.Visibility = pl.Equalizer == EqPreset.Custom ? Visibility.Visible : Visibility.Collapsed;
        var gains = Core.Audio.GraphicEq.Normalize(pl.EqBands);
        if (_eqSliders.Count == 0)
        {
            EqSliders.Columns = Core.Audio.GraphicEq.Frequencies.Length;
            for (int i = 0; i < Core.Audio.GraphicEq.Frequencies.Length; i++)
            {
                int band = i;
                var value = new TextBlock { Style = (Style)FindResource("MutedText"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
                // The app's slider is horizontal: turned a quarter, it rises from -12 dB at the bottom.
                var slider = new Slider
                {
                    Minimum = -Core.Audio.GraphicEq.MaxDb, Maximum = Core.Audio.GraphicEq.MaxDb, Width = 130, SmallChange = 0.5, LargeChange = 3,
                    TickFrequency = 0.5, IsSnapToTickEnabled = true, LayoutTransform = new RotateTransform(-90), HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 4)
                };
                var label = Core.Audio.GraphicEq.Label(Core.Audio.GraphicEq.Frequencies[i]) + " Hz";
                System.Windows.Automation.AutomationProperties.SetName(slider, label);
                slider.ValueChanged += (_, e) => EqBand_Changed(band, e.NewValue);
                var column = new StackPanel();
                column.Children.Add(value);
                column.Children.Add(slider);
                column.Children.Add(new TextBlock { Text = Core.Audio.GraphicEq.Label(Core.Audio.GraphicEq.Frequencies[i]), Style = (Style)FindResource("MutedText"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
                EqSliders.Children.Add(column);
                _eqSliders.Add((slider, value));
            }
        }
        for (int i = 0; i < _eqSliders.Count; i++)
        {
            _eqSliders[i].Slider.Value = gains[i];
            _eqSliders[i].Value.Text = FormatDb(gains[i]);
        }
    }

    private static string FormatDb(double db) => db.ToString("+0.#;-0.#;0", Loc.Instance.Culture) + " dB";

    private void EqBand_Changed(int band, double db)
    {
        _eqSliders[band].Value.Text = FormatDb(db);
        if (_loading || !IsLoaded) return;
        var pl = _settings.GetSettings().Player;
        var gains = Core.Audio.GraphicEq.Normalize(pl.EqBands);
        gains[band] = db;
        pl.EqBands = gains.ToList();
        // Saving applies the sound; wait for the slider to settle a little.
        _eqSave ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(200), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => { _eqSave!.Stop(); _settings.Save(); }, Dispatcher);
        _eqSave.Stop();
        _eqSave.Start();
    }

    private void EqReset_Click(object sender, RoutedEventArgs e)
    {
        var pl = _settings.GetSettings().Player;
        pl.EqBands = new double[Core.Audio.GraphicEq.Frequencies.Length].ToList();
        _loading = true;
        try { BuildEqSliders(pl); } finally { _loading = false; }
        _settings.Save();
    }
}

internal static class AutomationPropertiesHelper
{
    public static void SetName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);
}
