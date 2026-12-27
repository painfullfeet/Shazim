using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Shazim.App.Infrastructure;

/// <summary>
/// Developer aid for README screenshots: when SHAZIM_SNAPSHOT_DIR is set, writing a file
/// "&lt;name&gt;.request" in that folder renders the app's visible windows to "&lt;name&gt;.png"
/// (offscreen, so other windows on the desktop never end up in the picture).
/// Does nothing unless the variable is set.
/// </summary>
public static class DevSnapshot
{
    public static void Start(Dispatcher dispatcher)
    {
        var dir = Environment.GetEnvironmentVariable("SHAZIM_SNAPSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) =>
        {
            // "<any>.cmd" files drive the UI without touching the real mouse/keyboard:
            // "nav library", "track 3", "scroll end", "lang en", "close".
            foreach (var cmdFile in Directory.GetFiles(dir, "*.cmd"))
            {
                string cmd;
                try { cmd = File.ReadAllText(cmdFile).Trim(); File.Delete(cmdFile); } catch { continue; }
                try { _ = RunAsync(cmd); } catch { }
            }

            foreach (var request in Directory.GetFiles(dir, "*.request"))
            {
                var name = Path.GetFileNameWithoutExtension(request);
                try { File.Delete(request); } catch { continue; }
                int i = 0;
                foreach (Window w in Application.Current.Windows)
                {
                    if (!w.IsVisible || w.ActualWidth < 50) continue;
                    Render(w, Path.Combine(dir, i++ == 0 ? name + ".png" : $"{name}-{i}.png"));
                }
            }
        }, dispatcher);
        timer.Start();
    }

    private static async Task RunAsync(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var arg = parts.Length > 1 ? parts[1] : "";
        var main = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
        switch (parts[0])
        {
            case "nav": main?.CloseTrack(); main?.Navigate(arg); break;
            case "record":
            {
                // "record <name> <frames> <intervalMs>": a series of frames of the main window (for demo GIFs).
                var a = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var dir = Environment.GetEnvironmentVariable("SHAZIM_SNAPSHOT_DIR")!;
                int frames = a.Length > 1 && int.TryParse(a[1], out int f) ? Math.Clamp(f, 1, 400) : 30;
                int every = a.Length > 2 && int.TryParse(a[2], out int ms) ? Math.Clamp(ms, 20, 2000) : 80;
                if (main == null || a.Length == 0) break;
                for (int n = 0; n < frames; n++)
                {
                    Render(main, Path.Combine(dir, $"{a[0]}-{n:000}.png"));
                    await Task.Delay(every);
                }
                File.WriteAllText(Path.Combine(dir, a[0] + ".done"), frames.ToString());
                break;
            }
            case "lang": App.Current.ApplyLanguage(arg); break;
            case "close": main?.CloseTrack(); break;
            case "track":
                var library = (Core.Services.LibraryService)App.Current.Services.GetService(typeof(Core.Services.LibraryService))!;
                var tracks = await library.SearchAsync(null);
                if (int.TryParse(arg, out int i) && i < tracks.Count) main?.ShowTrack(tracks[i]);
                break;
            case "theme": Services.ThemeService.ApplyTheme(arg); break;
            case "fxstate":
            {
                var home = main == null ? null : FindChild<Views.HomeView>(main);
                File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("SHAZIM_SNAPSHOT_DIR")!, "fxstate.txt"), home?.DevState() ?? "no home view");
                break;
            }
            case "fakemusic": Services.MusicVisualizer.DevFakeMusic = arg != "off"; break;
            case "rainbow": Services.ThemeService.SetRainbow(arg != "off"); break;
            case "effect":
            {
                var settings = (SettingsService)App.Current.Services.GetService(typeof(SettingsService))!;
                settings.GetSettings().General.ButtonEffect = arg;
                settings.Save();
                break;
            }
            case "autocard":
            {
                var lib = (Core.Services.LibraryService)App.Current.Services.GetService(typeof(Core.Services.LibraryService))!;
                var all = await lib.SearchAsync(null);
                var controller = (Services.IdentifyController)App.Current.Services.GetService(typeof(Services.IdentifyController))!;
                if (all.Count > 0)
                    controller.ShowExternal(new Core.Recognition.IdentifyOutcome
                    {
                        Kind = Core.Recognition.IdentifyOutcomeKind.Match, Track = all[0], IsAuto = true, SourceApp = "Spotify", SourceName = "Spotify · Haut-parleurs"
                    });
                break;
            }
            case "accent":
                if (arg.StartsWith('#')) Services.ThemeService.ApplyAccent(Services.ThemeService.CustomKey, arg);
                else Services.ThemeService.ApplyAccent(arg, null);
                break;
            case "update":
                // A made-up release, to look at the "update available" card.
                main?.ShowUpdate(new Core.Updates.ReleaseInfo(new Version(9, 9, 0), "v9.9.0",
                    "## Nouveautés\n- Mises à jour depuis l'app\n- Nouveaux thèmes et couleur perso\n- Paroles synchronisées", "",
                    new[] { new Core.Updates.ReleaseAsset("Shazim-Setup-9.9.0.exe", "https://example.invalid/x.exe", 1) }));
                break;
            case "updatetest":
            {
                // Real check + download + checksum against GitHub, without installing.
                var updates = (Services.UpdateService)App.Current.Services.GetService(typeof(Services.UpdateService))!;
                var report = Path.Combine(Environment.GetEnvironmentVariable("SHAZIM_SNAPSHOT_DIR")!, "updatetest.txt");
                try
                {
                    var r = await updates.CheckAsync(manual: true);
                    var line = $"check: {r.Status} {r.Release?.DisplayVersion} {r.Message}";
                    if (r.Release != null && arg == "download")
                    {
                        var file = await updates.DownloadAsync(r.Release, null);
                        line += $"\ndownloaded and verified: {Path.GetFileName(file)} {new FileInfo(file).Length} bytes";
                    }
                    File.WriteAllText(report, line);
                }
                catch (Exception ex) { File.WriteAllText(report, "error: " + ex.Message); }
                break;
            }
            case "toast":
            case "widget":
            case "playing":
            {
                var lib = (Core.Services.LibraryService)App.Current.Services.GetService(typeof(Core.Services.LibraryService))!;
                var all = await lib.SearchAsync(null);
                if (all.Count == 0) break;
                var t = all[int.TryParse(arg, out int k) && k < all.Count ? k : 0];
                if (parts[0] == "toast")
                {
                    new ToastWindow(lib, t, "Auto Shazim · " + DateTime.Now.ToString("t"), () => { }).Show();
                    break;
                }
                // Made-up lyrics (not the song's), 4 s per line, 25 s into the song.
                var lrc = string.Join("\n", Enumerable.Range(0, 24).Select(n => $"[{n * 4 / 60:00}:{n * 4 % 60:00}.00]Ligne de démonstration numéro {n + 1}"));
                var now = (Services.NowPlayingService)App.Current.Services.GetService(typeof(Services.NowPlayingService))!;
                now.Simulate(t, new Core.Lyrics.PlaybackAnchor(t.Id, 25, DateTime.UtcNow), Core.Lyrics.TrackLyrics.FromLrc(lrc, null, false, 200));
                if (parts[0] == "widget") App.Current.ShowMiniWindow();
                else main?.ShowTrack(t);
                break;
            }
            case "play":
            {
                var lib = (Core.Services.LibraryService)App.Current.Services.GetService(typeof(Core.Services.LibraryService))!;
                var player = (Services.PlayerService)App.Current.Services.GetService(typeof(Services.PlayerService))!;
                var all = await lib.SearchAsync(null);
                if (all.Count > 0) player.PlayList(all, int.TryParse(arg, out int k) && k < all.Count ? k : 0);
                break;
            }
            case "player":
            {
                var player = (Services.PlayerService)App.Current.Services.GetService(typeof(Services.PlayerService))!;
                switch (arg)
                {
                    case "expand": player.IsExpanded = true; break;
                    case "collapse": player.IsExpanded = false; break;
                    case "about": main?.Expanded.ToggleAbout(); break;
                    case "next": player.Next(); break;
                    case "clip": player.ShowClip(true); break;
                    case "audio": player.ShowClip(false); break;
                    case "full": main?.SetFullScreen(!main.Expanded.FullScreen); break;
                    case "pause": player.Pause(); break;
                    case "resume": player.Resume(); break;
                    case "stop": player.Stop(); break;
                    case var s when s.StartsWith("speed:"): player.SetSpeed(double.Parse(s[6..], System.Globalization.CultureInfo.InvariantCulture)); break;
                    case var s when s.StartsWith("skip:"): player.Skip(double.Parse(s[5..], System.Globalization.CultureInfo.InvariantCulture)); break;
                    case var s when s.StartsWith("seek:"): player.Seek(double.Parse(s[5..], System.Globalization.CultureInfo.InvariantCulture)); break;
                }
                break;
            }
            case "playerstate":
            {
                var player = (Services.PlayerService)App.Current.Services.GetService(typeof(Services.PlayerService))!;
                var dir = Environment.GetEnvironmentVariable("SHAZIM_SNAPSHOT_DIR")!;
                File.WriteAllText(Path.Combine(dir, "playerstate.txt"),
                    $"track={player.Current?.Artist} - {player.Current?.Title}\nmode={player.Mode}\nplaying={player.IsPlaying}\nloading={player.IsLoading}\n" +
                    $"pos={player.Position:0.0}/{player.Duration:0.0}\nvideo={player.CurrentVideoId}\nnotice={player.Notice}\nupcoming={player.Upcoming.Count}\nclip={player.IsClip}\nexpanded={player.IsExpanded}");
                if (main != null && FindChild<Views.YouTubeHost>(main) is { } host)
                {
                    try
                    {
                        using var fs = File.Create(Path.Combine(dir, "video.png"));
                        await host.CaptureAsync(fs);
                    }
                    catch (Exception ex) { File.AppendAllText(Path.Combine(dir, "playerstate.txt"), "\ncapture: " + ex.Message); }
                }
                break;
            }
            case "trace":
            {
                // "trace <seconds>": what the player shows, every 50 ms (to measure how long a click takes to be heard).
                var player = (Services.PlayerService)App.Current.Services.GetService(typeof(Services.PlayerService))!;
                var lines = new List<string>();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                string last = "";
                while (watch.Elapsed.TotalSeconds < (int.TryParse(arg, out int secs) ? secs : 10))
                {
                    var state = $"{player.Mode} playing={player.IsPlaying} loading={player.IsLoading} pos={player.Position:0.0}/{player.Duration:0.0} {player.Current?.Title} {player.Notice}";
                    if (state != last) lines.Add($"{watch.ElapsedMilliseconds,6} {last = state}");
                    await Task.Delay(50);
                }
                File.WriteAllLines(Path.Combine(Environment.GetEnvironmentVariable("SHAZIM_SNAPSHOT_DIR")!, "trace.txt"), lines);
                break;
            }
            case "warm":
            {
                var lib = (Core.Services.LibraryService)App.Current.Services.GetService(typeof(Core.Services.LibraryService))!;
                var player = (Services.PlayerService)App.Current.Services.GetService(typeof(Services.PlayerService))!;
                var all = await lib.SearchAsync(null);
                if (int.TryParse(arg, out int w) && w < all.Count) player.Warm(all[w]);
                break;
            }
            case "map":
            {
                // "map <name> [script]": the picture of the radio map in <name>.png, after running a script in its page.
                var a = arg.Split(' ', 2);
                if (main == null || FindChild<Views.MapView>(main) is not { } map) break;
                var dir = Environment.GetEnvironmentVariable("SHAZIM_SNAPSHOT_DIR")!;
                using var ms = new MemoryStream();
                var result = await map.DevAsync(a.Length > 1 ? a[1] : "", ms);
                File.WriteAllText(Path.Combine(dir, a[0] + ".txt"), result);
                File.WriteAllBytes(Path.Combine(dir, a[0] + ".png"), ms.ToArray());
                break;
            }
            case "mapsearch":
                if (main != null && FindChild<Views.RadioView>(main) is { } found)
                    File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("SHAZIM_SNAPSHOT_DIR")!, "mapsearch.txt"), await found.DevSearch(arg));
                break;
            case "podcast":
                main?.Navigate("podcasts");
                main?.UpdateLayout();
                if (main != null && FindChild<Views.PodcastsView>(main) is { } pv) await pv.DevAsync(arg);
                break;
            case "playsettings": main?.ShowPlaybackSettings(); break;
            case "radioplay":
                main?.Navigate("radio");
                main?.UpdateLayout();
                if (main != null && FindChild<Views.RadioView>(main) is { } rv) rv.DevPlay(int.TryParse(arg, out int ri) ? ri : 0);
                break;
            case "found":
                main?.Navigate("home");
                main?.UpdateLayout();
                if (main != null && FindChild<Views.HomeView>(main) is { } hv) hv.DevFound(int.TryParse(arg, out int fi) ? fi : 0);
                break;
            case "playresult":
                if (main != null && FindChild<Views.SearchView>(main) is { } sv3) sv3.DevPlay(int.TryParse(arg, out int r) ? r : 0);
                break;
            case "search":
                main?.Navigate("search");
                main?.UpdateLayout();
                if (main != null && FindChild<Views.SearchView>(main) is { } sv2) sv2.DevSearch(arg);
                break;
            case "scroll":
                if (main != null && FindScroller(main) is { } sv)
                {
                    if (arg == "end") sv.ScrollToEnd();
                    else if (double.TryParse(arg, out var y)) sv.ScrollToVerticalOffset(y);
                }
                break;
        }
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is T t) return t;
            for (int k = 0; k < VisualTreeHelper.GetChildrenCount(d); k++) stack.Push(VisualTreeHelper.GetChild(d, k));
        }
        return null;
    }

    private static System.Windows.Controls.ScrollViewer? FindScroller(DependencyObject root)
    {
        // The biggest visible scroller is the page's own.
        System.Windows.Controls.ScrollViewer? best = null;
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is System.Windows.Controls.ScrollViewer { IsVisible: true } sv && sv.ScrollableHeight > 0 &&
                (best == null || sv.ActualHeight > best.ActualHeight)) best = sv;
            for (int k = 0; k < VisualTreeHelper.GetChildrenCount(d); k++) stack.Push(VisualTreeHelper.GetChild(d, k));
        }
        return best;
    }

    private static void Render(Window w, string path)
    {
        if (w.Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(w);
        int width = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);
        var rtb = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);

        // Paint the window background first (transparent windows keep their alpha).
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (w.Background is SolidColorBrush { Color.A: > 0 } bg)
                dc.DrawRectangle(bg, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        rtb.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }
}
