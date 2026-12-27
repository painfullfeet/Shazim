using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shazim.App.Services;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Recognition;
using Shazim.Core.Services;
using Shazim.Data.Repositories;

namespace Shazim.App;

public partial class App : Application
{
    private const string MutexName = "Shazim.SingleInstance";
    private const string ShowEventName = "Shazim.ShowWindow";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private IHost? _host;
    private TrayService? _tray;
    private HotkeyService? _hotkeys;
    private MainWindow? _main;
    private MiniWindow? _mini;
    private ILogger<App> _logger = new FileLogger<App>();
    private bool _exiting;

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host not started");
    public static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Infrastructure.DevSnapshot.Start(Dispatcher);
        Infrastructure.WheelSliders.Register();
        Infrastructure.WarmOnHover.Register();

        // The same exe is also the installer (Shazim-Setup*.exe / --setup) and the uninstaller (--uninstall).
        var setupMode = Setup.Installer.ModeFor(e.Args);
        if (setupMode != Setup.SetupMode.None)
        {
            // Package managers (winget): no window, Shazim is not started, the exit code tells the result.
            if (e.Args.Contains(Setup.Installer.SilentArg, StringComparer.OrdinalIgnoreCase))
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                RunSilentSetup(setupMode);
                return;
            }
            Infrastructure.Loc.Instance.SetLanguage("");
            ThemeService.ApplyDefault();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            DispatcherUnhandledException += (_, args) =>
            {
                args.Handled = true;
                MessageBox.Show(args.Exception.Message, "Shazim", MessageBoxButton.OK, MessageBoxImage.Warning);
            };
            bool quiet = e.Args.Contains("--quiet", StringComparer.OrdinalIgnoreCase);
            MainWindow = new Setup.SetupWindow(setupMode, quiet);
            MainWindow.Show();
            return;
        }

        Core.AppPaths.MigrateLegacyData();

        // Single instance: a second launch just brings the existing window forward.
        // A custom data folder (SHAZIM_DATA_DIR) is a separate profile with its own instance.
        string suffix = Core.AppPaths.IsCustomDataDirectory
            ? "." + Core.AppPaths.InstanceKey(Core.AppPaths.DataDirectory) : "";
        _mutex = new Mutex(true, MutexName + suffix, out bool isFirst);
        if (!isFirst)
        {
            // A jump list entry ("Shazam now", "Library"…): leave the command for the running Shazim.
            if (Core.Services.LaunchCommand.Parse(e.Args) is { } command) Core.Services.LaunchCommand.Hand(command);
            try { EventWaitHandle.OpenExisting(ShowEventName + suffix).Set(); } catch { }
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName + suffix);
        new Thread(() =>
        {
            while (_showEvent.WaitOne())
            {
                if (_exiting) break;
                var command = Core.Services.LaunchCommand.Take();
                Dispatcher.BeginInvoke(() => { if (command == null) ShowMainWindow(); else RunLaunchCommand(command); });
            }
        }) { IsBackground = true, Name = "SingleInstanceListener" }.Start();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            _logger.LogError(args.ExceptionObject as Exception, "Unhandled exception (terminating: {T})", args.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _logger.LogError(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };

        try
        {
            _host = BuildHost();
            _logger.LogDebug("Starting host");
            _host.Start();
            _logger.LogDebug("Host started");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Startup failed");
            MessageBox.Show(Loc.T("app.start_failed") + "\n" + ex.Message, "Shazim",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var settings = Services.GetRequiredService<SettingsService>();
        Core.CoreText.Resolver = key => Infrastructure.Loc.Instance.TryGet(key);
        Infrastructure.Loc.Instance.SetLanguage(settings.GetSettings().General.Language);
        ThemeService.Apply(settings.GetSettings().General);
        var auto = Services.GetRequiredService<AutoShazamService>();
        var controller = Services.GetRequiredService<IdentifyController>();
        Services.GetRequiredService<NowPlayingService>(); // follows every match from now on
        try { Services.GetRequiredService<DiscordStatusService>().Start(); } catch (Exception ex) { _logger.LogError(ex, "Discord status not started"); }
        try { Services.GetRequiredService<DesktopLyricsService>().Apply(); } catch (Exception ex) { _logger.LogError(ex, "Desktop lyrics not shown"); }
        try { Services.GetRequiredService<PlayerService>().RestoreSession(); } catch (Exception ex) { _logger.LogError(ex, "Player session not restored"); }

        _logger.LogDebug("Creating main window");
        _main = new MainWindow(Services);
        MainWindow = _main; // not the desktop lyrics overlay, created first when it is on
        _logger.LogDebug("Main window created");

        // Developer measurement: process start → first frame of the main window, then quit.
        var probe = Environment.GetEnvironmentVariable("SHAZIM_STARTUP_PROBE");
        if (!string.IsNullOrWhiteSpace(probe))
            _main.ContentRendered += (_, _) =>
            {
                var ms = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
                File.AppendAllText(probe, $"{ms:F0}\n");
                Dispatcher.BeginInvoke(ExitApp, DispatcherPriority.ApplicationIdle);
            };

        // The tray menu is built from code: rebuild it in the new colours.
        bool trayQueued = false;
        ThemeService.Changed += (_, _) =>
        {
            if (trayQueued) return;
            trayQueued = true;
            Dispatcher.BeginInvoke(async () =>
            {
                await Task.Delay(600); // the colour slider sends many changes
                trayQueued = false;
                if (!_exiting) CreateTray();
            });
        };

        auto.StatusChanged += (_, _) => Dispatcher.BeginInvoke(() => _tray?.SetAutoShazam(auto.IsEnabled, auto.StatusText));
        auto.TrackDetected += (_, outcome) => Dispatcher.BeginInvoke(() =>
        {
            controller.ShowExternal(outcome);
            NotifyTrack(outcome, isAuto: true);
        });
        controller.Completed += (_, outcome) => NotifyTrack(outcome, isAuto: false);

        // Lighter start: the notification icon (WinForms), the hotkeys and the startup entry
        // are set up once the first window is on screen.
        Dispatcher.BeginInvoke(() =>
        {
            if (_exiting) return;
            CreateTray();
            _hotkeys = new HotkeyService();
            ApplyHotkeys();
            settings.Saved += (_, _) => Dispatcher.BeginInvoke(ApplyHotkeys);

            // Keep the Windows startup entry in sync with the setting.
            if (!Core.AppPaths.IsCustomDataDirectory)
                try { StartupService.Apply(settings.GetSettings().General.StartWithWindows); }
                catch (Exception ex) { _logger.LogWarning("Startup entry not updated: {Message}", ex.Message); }
        }, DispatcherPriority.ApplicationIdle);

        bool launchedAtLogin = e.Args.Contains(StartupService.MinimizedArg, StringComparer.OrdinalIgnoreCase);
        if (launchedAtLogin && settings.GetSettings().General.StartMinimized)
            _logger.LogInformation("Started minimized in the notification area");
        else
            ShowMainWindow();

        // Taskbar: player buttons in the thumbnail, and the jump list.
        try
        {
            if (_main != null) TaskbarService.AttachThumbButtons(_main, Services.GetRequiredService<PlayerService>());
            TaskbarService.ApplyJumpList();
        }
        catch (Exception ex) { _logger.LogWarning("Taskbar extras not set: {Message}", ex.Message); }
        if (Core.Services.LaunchCommand.Parse(e.Args) is { } startCommand)
            Dispatcher.BeginInvoke(() => RunLaunchCommand(startCommand), DispatcherPriority.ApplicationIdle);

        _logger.LogInformation("Shazim started");
        _ = CheckUpdatesLaterAsync();
        _ = BackupLibraryLaterAsync();
        // Shazam changed its service: the fix comes as an update, so look for one right away.
        Services.GetRequiredService<IdentificationService>().ServiceChanged += (_, _) => Dispatcher.BeginInvoke(() => _ = LookForFixAsync());
        _ = ScanMusicAsync(TimeSpan.FromSeconds(12));
        _ = WatchNewReleasesAsync();
        _ = WatchPodcastsAsync();
        _ = RetryOfflineShazamsAsync();
        _ = PrepareYtDlpAsync();
    }

    /// <summary>
    /// Once a day (checked every 6 hours while Shazim runs, first well after start-up): tells about the
    /// releases of the library's artists that were never announced.
    /// </summary>
    private async Task WatchNewReleasesAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(90));
        var releases = Services.GetRequiredService<Core.Catalog.NewReleasesService>();
        while (!_exiting)
        {
            try
            {
                var n = Services.GetRequiredService<SettingsService>().GetSettings().Notifications;
                if (n.NewReleases)
                {
                    var all = await releases.GetAsync();
                    // Only this week's releases are worth a notification (older ones wait in the tab).
                    var recent = all.Where(r => r.Album.Released is { } d && (DateTime.Today - d.Date).TotalDays <= 7).ToList();
                    var fresh = await releases.TakeUnannouncedAsync(recent);
                    if (fresh.Count > 0 && n.Enabled && !_exiting) NotifyReleases(fresh);
                }
            }
            catch (Exception ex) { _logger.LogInformation("New releases not checked: {Message}", ex.Message); }
            await Task.Delay(TimeSpan.FromHours(6));
        }
    }

    /// <summary>Every 3 hours: did the podcasts followed publish something? Only the number in the menu tells.</summary>
    private async Task WatchPodcastsAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(15));
        var podcasts = Services.GetRequiredService<Core.Podcasts.PodcastService>();
        while (!_exiting)
        {
            try { if (podcasts.Followed().Count > 0) await podcasts.CheckNewAsync(); }
            catch (Exception ex) { _logger.LogInformation("Podcasts not checked: {Message}", ex.Message); }
            await Task.Delay(TimeSpan.FromHours(3));
        }
    }

    /// <summary>
    /// Shazams made offline are sent again when Windows says the network is back, and every two minutes
    /// while some are waiting. Found songs are told in one notification.
    /// </summary>
    private async Task RetryOfflineShazamsAsync()
    {
        var pending = Services.GetRequiredService<PendingShazamService>();
        var recognizer = Services.GetRequiredService<IMusicRecognitionService>() as ISignatureRecognizer;
        if (recognizer == null) return;
        var wake = new SemaphoreSlim(0);
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (_, e) => { if (e.IsAvailable) wake.Release(); };
        pending.Changed += (_, _) => { if (pending.Count > 0) wake.Release(); };
        await Task.Delay(TimeSpan.FromSeconds(20));
        while (!_exiting)
        {
            if (pending.Count > 0)
            {
                try
                {
                    if (System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
                    {
                        var found = await pending.RetryAsync(recognizer);
                        if (found.Count > 0 && !_exiting) Dispatcher.BeginInvoke(() => NotifyOfflineFound(found));
                    }
                }
                catch (Exception ex) { _logger.LogInformation("Offline Shazams not sent: {Message}", ex.Message); }
            }
            // A network change or a new pending Shazam wakes the loop early; otherwise every 2 minutes.
            await wake.WaitAsync(pending.Count > 0 ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(30));
            await Task.Delay(TimeSpan.FromSeconds(5)); // let the connection settle
            while (wake.CurrentCount > 0) wake.Wait(0);
        }
    }

    private void NotifyOfflineFound(IReadOnlyList<PendingMatch> found)
    {
        var n = Services.GetRequiredService<SettingsService>().GetSettings().Notifications;
        if (!n.Enabled) return;
        var first = found[0].Track;
        string title = found.Count == 1 ? Loc.T("offline.found_one") : Loc.F("offline.found_many", found.Count);
        string text = found.Count == 1 ? $"{first.DisplayTitle} · {first.DisplayArtist}"
            : string.Join(", ", found.Select(f => f.Track.DisplayTitle).Take(4));
        void Open() { ShowMainWindow(); if (found.Count == 1) ShowTrackInMain(first); else NavigateMain("library"); }
        _tray?.Notify(title, text, Open, n.Sound);
    }

    private void NotifyReleases(IReadOnlyList<Core.Catalog.NewRelease> fresh)
    {
        var n = Services.GetRequiredService<SettingsService>().GetSettings().Notifications;
        string title = fresh.Count == 1 ? Loc.F("releases.notify_one", fresh[0].Artist) : Loc.F("releases.notify_many", fresh.Count);
        string text = fresh.Count == 1 ? fresh[0].Album.Title
            : string.Join(", ", fresh.Select(r => r.Artist).Distinct(StringComparer.OrdinalIgnoreCase).Take(4));
        void Open() { ShowMainWindow(); _main?.ShowNewReleases(); }
        _tray?.Notify(title, text, Open, n.Sound);
    }

    /// <summary>Gets yt-dlp ready in the background (first start, then weekly), so the first song does not wait.</summary>
    private async Task PrepareYtDlpAsync()
    {
        try
        {
            if (!Services.GetRequiredService<SettingsService>().GetSettings().Player.UseYtDlp) return;
            await Task.Delay(TimeSpan.FromSeconds(15));
            var ytdlp = Services.GetRequiredService<Core.Video.YtDlpService>();
            if (await ytdlp.EnsureAsync()) ytdlp.StandBy();
            await PrecacheRecentAsync();
            // Each new Shazam is downloaded too (a little later, once the library has it).
            var library = Services.GetRequiredService<LibraryService>();
            var debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            debounce.Tick += async (_, _) => { debounce.Stop(); await PrecacheRecentAsync(); };
            library.Changed += (_, _) => Dispatcher.BeginInvoke(() => { debounce.Stop(); debounce.Start(); });
        }
        catch (Exception ex)
        {
            _logger.LogWarning("yt-dlp not prepared: {Message}", ex.Message);
        }
    }

    /// <summary>With "save my Shazams" on: the recent Shazams are saved as music files in Documents\Shazim.</summary>
    public async Task SaveRecentShazamsAsync()
    {
        try
        {
            var p = Services.GetRequiredService<SettingsService>().GetSettings().Player;
            if (!p.SaveShazams) return;
            var all = await Services.GetRequiredService<LibraryService>().GetAllAsync();
            var recent = all.Where(t => t.LastDetectedAt != null).OrderByDescending(t => t.LastDetectedAt).Take(8);
            Services.GetRequiredService<MusicDownloadService>().SaveMany(recent);
        }
        catch (Exception ex) { _logger.LogWarning("Shazams not saved: {Message}", ex.Message); }
    }

    /// <summary>The 8 most recent Shazams are downloaded ahead, so they play at once.</summary>
    private async Task PrecacheRecentAsync()
    {
        _ = SaveRecentShazamsAsync();
        var p = Services.GetRequiredService<SettingsService>().GetSettings().Player;
        if (!p.UseYtDlp || !p.Precache) return;
        var all = await Services.GetRequiredService<LibraryService>().GetAllAsync();
        var local = Services.GetRequiredService<Core.Local.LocalMusicLibrary>();
        var cache = Services.GetRequiredService<Core.Video.AudioCacheService>();
        foreach (var t in all.Where(t => t.LastDetectedAt != null).OrderByDescending(t => t.LastDetectedAt).Take(8))
            if ((!p.UseLocalFiles || local.Find(t) == null) && cache.Find(t) == null) cache.Enqueue(t);
    }

    /// <summary>Indexes the user's music folders in the background (only new or changed files are read).</summary>
    public async Task ScanMusicAsync(TimeSpan delay)
    {
        try
        {
            var p = Services.GetRequiredService<SettingsService>().GetSettings().Player;
            if (!p.UseLocalFiles) return;
            await Task.Delay(delay);
            await Services.GetRequiredService<Core.Local.LocalMusicLibrary>().ScanAsync(MusicFolders(p));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Music scan skipped: {Message}", ex.Message);
        }
    }

    public static IReadOnlyList<string> MusicFolders(PlayerSettings p) =>
        p.MusicFolders.Count > 0 ? p.MusicFolders : new[] { Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) };

    /// <summary>A copy of the library once a week (backups\shazim-*.db), well after start-up.</summary>
    private async Task BackupLibraryLaterAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30));
            await LibraryBackups.RunIfDueAsync(Services.GetRequiredService<LibraryService>());
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Library backup skipped: {Message}", ex.Message);
        }
    }

    private bool _lookedForFix;

    /// <summary>
    /// Once per run, when the recognition service stops understanding Shazim: checks GitHub at once (even if
    /// already checked today or that version was skipped) and offers the update when there is one.
    /// </summary>
    private async Task LookForFixAsync()
    {
        if (_lookedForFix || _exiting) return;
        _lookedForFix = true;
        try
        {
            var result = await Services.GetRequiredService<UpdateService>().CheckAsync(manual: true);
            _logger.LogInformation("Recognition service changed; update check: {Status}", result.Status.ToString());
            if (result.Status == UpdateCheckStatus.Failed) _lookedForFix = false; // offline: try again next time
            if (result is { Status: UpdateCheckStatus.Available, Release: { } release } && !_exiting)
                _main?.ShowUpdate(release);
        }
        catch (Exception ex)
        {
            _lookedForFix = false;
            _logger.LogWarning("Update check after a service change failed: {Message}", ex.Message);
        }
    }

    /// <summary>Once a day, a little after start-up (never slows the first window down).</summary>
    private async Task CheckUpdatesLaterAsync()
    {
        try
        {
            var updates = Services.GetRequiredService<UpdateService>();
            if (!updates.AutoCheckDue() || Environment.GetEnvironmentVariable("SHAZIM_NO_UPDATE_CHECK") == "1") return;
            await Task.Delay(TimeSpan.FromSeconds(8));
            var result = await updates.CheckAsync(manual: false);
            if (result is { Status: UpdateCheckStatus.Available, Release: { } release } && !_exiting)
                _main?.ShowUpdate(release);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Update check skipped: {Message}", ex.Message);
        }
    }

    private void CreateTray()
    {
        var auto = Services.GetRequiredService<AutoShazamService>();
        var controller = Services.GetRequiredService<IdentifyController>();
        _tray?.Dispose();
        _tray = new TrayService(
            open: ShowMainWindow,
            identify: () => _ = controller.StartAsync(),
            toggleAuto: auto.Toggle,
            openMini: ShowMiniWindow,
            exit: ExitApp);
        _tray.SetAutoShazam(auto.IsEnabled, auto.StatusText);
    }

    /// <summary>Switches the UI language live: bindings update, code-built views are rebuilt.</summary>
    public void ApplyLanguage(string code)
    {
        Infrastructure.Loc.Instance.SetLanguage(code);
        _main?.RebuildViews();
        CreateTray();
        TaskbarService.ApplyJumpList();
        _mini?.Close();
    }

    private IHost BuildHost()
    {
        Directory.CreateDirectory(Core.AppPaths.DataDirectory);
        var dbPath = Core.AppPaths.DatabaseFile;

        return new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton(typeof(ILogger<>), typeof(FileLogger<>));

                services.AddSingleton<SettingsService>();
                services.AddSingleton<IAppHttpClientFactory, SharedHttpClientFactory>();

                services.AddSingleton<ITrackRepository>(sp =>
                    SqliteTrackRepository.ForFile(dbPath, sp.GetRequiredService<ILogger<SqliteTrackRepository>>()));
                services.AddSingleton<LibraryService>();
                services.AddSingleton<DeduplicationService>();

                services.AddSingleton<IAudioCaptureService, AudioCaptureService>();
                services.AddSingleton<IMusicRecognitionService, ShazamRecognitionService>();
                services.AddSingleton<PendingShazamService>();
                services.AddSingleton<IdentificationService>();

                services.AddSingleton<IdentifyController>();
                services.AddSingleton<PreviewPlayer>();
                services.AddSingleton<MusicVisualizer>();
                services.AddSingleton<UpdateService>();
                services.AddSingleton(sp => new Core.Lyrics.LyricsService(sp.GetRequiredService<IAppHttpClientFactory>(),
                    sp.GetRequiredService<ILogger<Core.Lyrics.LyricsService>>(), System.IO.Path.Combine(Core.AppPaths.DataDirectory, "lyrics"),
                    () => sp.GetRequiredService<SettingsService>().GetSettings().Lyrics.Provider,
                    () => sp.GetRequiredService<SettingsService>().GetSettings().Lyrics.WordByWord,
                    (t, ct) => sp.GetRequiredService<Core.Video.YouTubeVideoService>().SongSecondsAsync(t, ct)));
                services.AddSingleton<Core.Services.TrackExtrasService>();
                services.AddSingleton<Core.Lyrics.LyricsOffsets>();
                services.AddSingleton<Core.Lyrics.LyricsTranslator>();
                services.AddSingleton<Core.Lyrics.LyricsFinder>();
                services.AddSingleton<NowPlayingService>();
                services.AddSingleton<SleepTimerService>();
                services.AddSingleton<LyricsClock>();
                services.AddSingleton<Core.Social.DiscordPresence>();
                services.AddSingleton<DiscordStatusService>();
                services.AddSingleton<DesktopLyricsService>();
                services.AddSingleton<Core.Catalog.CatalogSearchService>();
                services.AddSingleton<Core.Catalog.DeezerCatalogService>();
                services.AddSingleton<Core.Catalog.MusicSearch>();
                services.AddSingleton<Core.Catalog.SimilarSongs>();
                services.AddSingleton<Core.Catalog.NewReleasesService>();
                services.AddSingleton<Core.Catalog.ChartsService>();
                services.AddSingleton(sp => new Core.Catalog.ConcertService(sp.GetRequiredService<IAppHttpClientFactory>(),
                    sp.GetRequiredService<ILogger<Core.Catalog.ConcertService>>(), () => sp.GetRequiredService<SettingsService>().GetSettings().Concerts.TicketmasterKey));
                services.AddSingleton<Core.Services.MusicBrainzService>();
                services.AddSingleton<Core.Radio.RadioService>();
                services.AddSingleton<Core.Podcasts.PodcastService>();
                services.AddSingleton(sp =>
                {
                    var s = ActivatorUtilities.CreateInstance<SuggestionService>(sp);
                    var settings = sp.GetRequiredService<SettingsService>();
                    s.Discovery = () => settings.GetSettings().Player.Discovery;
                    s.Blocked = () => settings.GetSettings().Player.BlockedArtists.ToList();
                    return s;
                });
                services.AddSingleton<Core.Video.YtDlpService>();
                services.AddSingleton<Core.Player.ListeningLog>();
                services.AddSingleton<Core.Library.PlaylistService>();
                services.AddSingleton<Core.Library.PinService>();
                services.AddSingleton<MusicDownloadService>();
                services.AddSingleton(sp => new Core.Video.AudioCacheService(
                    sp.GetRequiredService<Core.Video.YtDlpService>(), sp.GetRequiredService<Core.Video.YouTubeVideoService>(),
                    sp.GetRequiredService<ILogger<Core.Video.AudioCacheService>>(), () =>
                    {
                        var p = sp.GetRequiredService<SettingsService>().GetSettings().Player;
                        return new Core.Video.AudioCacheOptions(p.UseYtDlp && p.Precache, p.CacheMaxMb * 1024L * 1024, p.SoundCloud);
                    }));
                services.AddSingleton(sp => new Core.Video.YouTubeVideoService(sp.GetRequiredService<IAppHttpClientFactory>(),
                    sp.GetRequiredService<ILogger<Core.Video.YouTubeVideoService>>(), () => sp.GetRequiredService<SettingsService>().GetSettings().Player.YouTubeApiKey));
                services.AddSingleton<Core.Local.LocalMusicLibrary>();
                services.AddSingleton<PlayerService>();
                services.AddSingleton<MediaControlsService>();
                services.AddSingleton<AutoShazamService>();
                services.AddHostedService(sp => sp.GetRequiredService<AutoShazamService>());
            })
            .Build();
    }

    private void ApplyHotkeys()
    {
        if (_hotkeys == null) return;
        _hotkeys.UnregisterAll();
        var hk = Services.GetRequiredService<SettingsService>().GetSettings().Hotkeys;
        if (!hk.Enabled) return;

        var controller = Services.GetRequiredService<IdentifyController>();
        var auto = Services.GetRequiredService<AutoShazamService>();
        if (!_hotkeys.Register(hk.Identify, () => _ = controller.StartAsync()))
            _logger.LogWarning("Hotkey {Gesture} unavailable", hk.Identify);
        if (!_hotkeys.Register(hk.ToggleAuto, auto.Toggle))
            _logger.LogWarning("Hotkey {Gesture} unavailable", hk.ToggleAuto);
    }

    private void NotifyTrack(Core.Recognition.IdentifyOutcome outcome, bool isAuto)
    {
        var n = Services.GetRequiredService<SettingsService>().GetSettings().Notifications;
        if (!n.Enabled || (n.AutoOnly && !isAuto)) return;
        if (outcome.Kind != Core.Recognition.IdentifyOutcomeKind.Match || outcome.Track == null) return;

        // Results are already on screen when the window is in front.
        if (_main is { IsVisible: true, IsActive: true, WindowState: not WindowState.Minimized }) return;

        var track = outcome.Track;
        void Open() { ShowMainWindow(); ShowTrackInMain(track); }

        if (n.Style == NotificationStyle.Popup)
        {
            var badge = (isAuto ? Loc.T("mainwin.auto_shazim") : Loc.T("toast.found")) + " · " + DateTime.Now.ToString("t", Loc.Instance.Culture)
                + (string.IsNullOrEmpty(outcome.SourceApp) ? "" : " · " + outcome.SourceApp);
            if (_toast is { IsLoaded: true })
                _toast.Show(track, badge);
            else
            {
                _toast = new ToastWindow(Services.GetRequiredService<LibraryService>(), track, badge, Open);
                _toast.Closed += (s, _) => { if (ReferenceEquals(_toast, s)) _toast = null; };
                _toast.Show();
            }
            return;
        }
        _tray?.Notify(track.DisplayTitle, track.DisplayArtist + (isAuto ? "  ·  " + Loc.T("mainwin.auto_shazim") : ""), Open, n.Sound);
    }

    private ToastWindow? _toast;

    /// <summary>Opens the track sheet in the main window.</summary>
    public void ShowTrackInMain(Core.Models.Track track) => _main?.ShowTrack(track);

    public void NavigateMain(string page) => _main?.Navigate(page);

    /// <summary>Shows the main window on the concerts settings.</summary>
    public void ShowConcertSettings()
    {
        ShowMainWindow();
        _main?.ShowConcertSettings();
    }

    /// <summary>Shows the main window on the artist's page.</summary>
    public void ShowArtist(string artist)
    {
        ShowMainWindow();
        _main?.ShowArtist(artist);
    }

    /// <summary>Runs a jump list command (already checked by <see cref="Core.Services.LaunchCommand"/>).</summary>
    private void RunLaunchCommand(string command)
    {
        var player = Services.GetRequiredService<PlayerService>();
        switch (command)
        {
            case Core.Services.LaunchCommand.Shazam: _ = Services.GetRequiredService<IdentifyController>().StartAsync(); break;
            case Core.Services.LaunchCommand.Auto: Services.GetRequiredService<AutoShazamService>().Toggle(); break;
            case Core.Services.LaunchCommand.PlayPause: player.TogglePlay(); break;
            case Core.Services.LaunchCommand.Next: player.Next(); break;
            case Core.Services.LaunchCommand.Previous: player.Previous(); break;
            default:
                ShowMainWindow();
                if (command.StartsWith("page:")) NavigateMain(command[5..]);
                break;
        }
    }

    public void ShowMainWindow()
    {
        if (_main == null) return;
        if (!_main.IsVisible) _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        _main.Topmost = true;  // reliably bring to front
        _main.Topmost = false;
        _main.Focus();
    }

    public void ShowMiniWindow()
    {
        if (_mini == null)
        {
            _mini = new MiniWindow(Services);
            _mini.Closed += (_, _) => _mini = null;
        }
        _mini.Show();
        _mini.Activate();
    }

    /// <summary>Called when the main window is closed by the user.</summary>
    public void OnMainWindowClosing()
    {
        var settings = Services.GetRequiredService<SettingsService>().GetSettings();
        if (!settings.General.CloseToTray) Dispatcher.BeginInvoke(ExitApp);
    }

    public bool IsExiting => _exiting;

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _showEvent?.Set();
        _toast?.Close();
        _mini?.Close();
        _main?.Close();
        Shutdown();
    }

    private async void RunSilentSetup(Setup.SetupMode mode)
    {
        int exitCode = 0;
        try { await Setup.Installer.RunSilentAsync(mode); }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Silent setup failed");
            exitCode = 1;
        }
        Shutdown(exitCode);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        try { Services.GetService<PlayerService>()?.FlushListen(); } catch (Exception) { }
        try { Services.GetService<PlayerService>()?.SaveSession(); } catch (Exception) { }
        try { Services.GetService<Core.Social.DiscordPresence>()?.Dispose(); } catch (Exception) { }
        try
        {
            _hotkeys?.Dispose();
            _tray?.Dispose();
            _host?.StopAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            _host?.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Shutdown error");
        }
        _showEvent?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger.LogError(e.Exception, "UI exception");
        e.Handled = true;
        MessageBox.Show(Loc.F("app.ui_error", e.Exception.Message),
            "Shazim", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

/// <summary>One HttpClient for the whole app, with connection recycling.</summary>
public sealed class SharedHttpClientFactory : IAppHttpClientFactory, IDisposable
{
    private readonly HttpClient _client = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false, // NetEase's lyrics search finds nothing once its own cookie is sent back
        ConnectTimeout = TimeSpan.FromSeconds(8)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan // per-request timeouts are set by each service
    };

    public HttpClient CreateClient() => _client;
    public void Dispose() => _client.Dispose();
}
