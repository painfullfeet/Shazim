using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shazim.Core.Models;

namespace Shazim.App.Infrastructure;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

/// <summary>List row wrapper so favorite changes refresh without reloading the list.</summary>
public sealed class TrackItem : ObservableObject
{
    private bool _isFavorite;

    public TrackItem(Track track, Detection? detection = null)
    {
        Track = track;
        Detection = detection;
        _isFavorite = track.IsFavorite;
    }

    public Track Track { get; }
    public Detection? Detection { get; }

    public bool IsFavorite
    {
        get => _isFavorite;
        set { if (Set(ref _isFavorite, value)) Track.IsFavorite = value; }
    }

    private bool _isPinned;
    /// <summary>Pinned at the top of the library.</summary>
    public bool IsPinned
    {
        get => _isPinned;
        set { if (Set(ref _isPinned, value)) { OnPropertyChanged(nameof(PinIcon)); OnPropertyChanged(nameof(PinTip)); } }
    }
    public Geometry? PinIcon => IconView.Get(_isPinned ? "IconPushPinFill" : "IconPushPin");
    public string PinTip => Loc.T(_isPinned ? "pins.unpin" : "pins.pin");

    public string Title => Track.DisplayTitle;
    public string Artist => Track.DisplayArtist;
    public string Album => Track.DisplayAlbum;
    public string ArtUrl => Track.AlbumArtUrl;
    public string Initial => ArtInitial.Of(Track);
    public string AccessibleName => $"{Title}, {Artist}";
    public override string ToString() => AccessibleName;

    public string CountLabel => Track.DetectionCount switch
    {
        0 => "",
        var n => Loc.F("fmt.shazimed_times", Formats.Times(n))
    };

    private bool _isPlaying;
    public bool IsPlaying { get => _isPlaying; set { if (Set(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayIcon)); } }
    public Geometry? PlayIcon => IconView.Get(_isPlaying ? "IconPauseFill" : "IconPlayFill");
    public bool HasPreview => Track.HasPreview;

    /// <summary>The bottom player is on this track (playing or paused).</summary>
    private bool _isCurrent;
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }

    public string DurationLabel => Track.DurationMs > 0 ? Views.PlayerBar.Clock(Track.DurationMs / 1000.0) : "";

    /// <summary>"Discovery · 2001 · Dance"</summary>
    public string AlbumLine => string.Join(" · ", new[] { Track.DisplayAlbum, Track.ReleaseYear, Track.Genre }.Where(s => !string.IsNullOrWhiteSpace(s)));

    /// <summary>Saved as a music file in Documents\Shazim.</summary>
    public bool IsSaved => Services.MusicDownloadService.Existing(Track) != null;

    /// <summary>Plays at once: the user's file or already downloaded.</summary>
    public bool IsOffline
    {
        get
        {
            var sp = App.Current.Services;
            return (sp.GetService(typeof(Core.Video.AudioCacheService)) as Core.Video.AudioCacheService)?.Find(Track) != null ||
                   (sp.GetService(typeof(Core.Local.LocalMusicLibrary)) as Core.Local.LocalMusicLibrary)?.Find(Track) != null;
        }
    }

    public string BadgeText => IsSaved ? Loc.T("library.badge_saved") : IsOffline ? Loc.T("library.badge_offline") : "";
    public bool HasBadge => BadgeText.Length > 0;

    /// <summary>Recomputes the badges (after a download).</summary>
    public void RefreshBadges()
    {
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(HasBadge));
    }

    /// <summary>Mirrors the bottom player's state on this row.</summary>
    public void SyncWith(Services.PlayerService player)
    {
        IsCurrent = player.Current != null && (player.Current.Id == Track.Id ||
            (string.Equals(player.Current.Artist, Track.Artist, StringComparison.OrdinalIgnoreCase) &&
             string.Equals(player.Current.Title, Track.Title, StringComparison.OrdinalIgnoreCase)));
        IsPlaying = IsCurrent && player.IsPlaying;
    }

    public string LastHeardLabel => Track.LastDetectedAt is { } d ? Formats.Relative(d) : "";

    public string TimeLabel => Detection?.FormattedTime ?? "";
    public string ModeLabel => Detection == null ? "" : Detection.IsAuto ? "Auto" : "Manuel";
    public string DayLabel => Detection?.DayLabel ?? "";
}

public static class Formats
{

    /// <summary>"à l'instant", "il y a 5 min", "hier à 21:04", "3 nov. 2026".</summary>
    public static string Relative(DateTime utc)
    {
        var local = utc.Kind == DateTimeKind.Local ? utc : utc.ToLocalTime();
        var ago = DateTime.Now - local;
        var culture = Loc.Instance.Culture;
        if (ago < TimeSpan.FromMinutes(1)) return Loc.T("fmt.just_now");
        if (ago < TimeSpan.FromHours(1)) return Loc.F("fmt.minutes_ago", (int)ago.TotalMinutes);
        if (local.Date == DateTime.Today) return Loc.F("fmt.today_at", local.ToString("t", culture));
        if (local.Date == DateTime.Today.AddDays(-1)) return Loc.F("fmt.yesterday_at", local.ToString("t", culture));
        return local.ToString(local.Year == DateTime.Now.Year ? "d MMM" : "d MMM yyyy", culture);
    }

    public static string Full(DateTime utc)
    {
        var local = utc.Kind == DateTimeKind.Local ? utc : utc.ToLocalTime();
        var culture = Loc.Instance.Culture;
        return Loc.F("fmt.full_date", local.ToString("D", culture), local.ToString("t", culture));
    }

    public static string Times(int n) => n switch { 0 => Loc.T("fmt.never"), 1 => Loc.T("fmt.once"), _ => Loc.F("fmt.times", n) };
}

/// <summary>Brand colours of the streaming platforms, for the "Disponible sur" buttons.</summary>
public static class PlatformColors
{
    public static Color For(string platform) => platform switch
    {
        "Spotify" => Color.FromRgb(0x1E, 0xD7, 0x60),
        "Apple Music" => Color.FromRgb(0xFA, 0x24, 0x3C),
        "Cider" => Color.FromRgb(0xB0, 0x5C, 0xF6),
        "Deezer" => Color.FromRgb(0xA2, 0x38, 0xFF),
        "YouTube Music" or "YouTube" => Color.FromRgb(0xFF, 0x00, 0x33),
        _ => Color.FromRgb(0xA3, 0x9E, 0xC6)
    };
}

/// <summary>The Shazim logo and icon, embedded in the executable.</summary>
public static class Brand
{
    private static ImageSource? _logo;
    private static bool _loaded;

    public static ImageSource? Logo
    {
        get
        {
            if (_loaded) return _logo;
            _loaded = true;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri("pack://application:,,,/Assets/logo.png");
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                _logo = bmp;
            }
            catch { _logo = null; }
            return _logo;
        }
    }

    /// <summary>Opens the embedded .ico (multi-size), or null.</summary>
    public static System.IO.Stream? OpenIcon()
    {
        try { return Application.GetResourceStream(new Uri("pack://application:,,,/Assets/icon.ico"))?.Stream; }
        catch { return null; }
    }
}

public static class ArtInitial
{
    public static string Of(Track t)
    {
        var s = !string.IsNullOrWhiteSpace(t.Artist) ? t.Artist : t.Title;
        foreach (var c in s ?? "")
            if (char.IsLetterOrDigit(c)) return char.ToUpperInvariant(c).ToString();
        return "♪";
    }
}

/// <summary>
/// Loads cover art from a URL, decoded at the size it is displayed (saves memory),
/// with a small in-memory cache. ConverterParameter = decode width in pixels.
/// </summary>
public sealed class ArtworkConverter : IValueConverter
{
    private static readonly Dictionary<string, BitmapImage> Cache = new();
    private static readonly LinkedList<string> Order = new();
    private const int MaxEntries = 300;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string url || string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return null; // artwork comes from the network: https only, never a local path

        int width = parameter is string p && int.TryParse(p, out var w) ? w : 300;
        var key = width + "|" + url;
        if (Cache.TryGetValue(key, out var cached)) return cached;

        try
        {
            // Ask the CDN for an image close to the displayed size, and keep it on disk.
            var sized = SizedUrl(url, (int)Math.Ceiling(width * DpiScale()));
            var source = DiskCache.TryGet(sized, out var file) ? new Uri(file) : new Uri(sized);
            if (!source.IsFile) DiskCache.Fetch(sized);

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = source;
            bmp.DecodePixelWidth = (int)(width * DpiScale());
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.EndInit();

            Cache[key] = bmp;
            Order.AddLast(key);
            if (Order.Count > MaxEntries)
            {
                Cache.Remove(Order.First!.Value);
                Order.RemoveFirst();
            }
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static readonly System.Text.RegularExpressions.Regex AppleSize =
        new(@"/\d+x\d+(\w*)\.(jpg|jpeg|png|webp)$", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>mzstatic.com (Apple) URLs encode the size: ".../800x800cc.jpg".</summary>
    internal static string SizedUrl(string url, int pixels)
    {
        if (!url.Contains("mzstatic.com", StringComparison.OrdinalIgnoreCase)) return url;
        int size = pixels <= 120 ? 120 : pixels <= 200 ? 200 : pixels <= 400 ? 400 : 600;
        return AppleSize.Replace(url, m => $"/{size}x{size}{m.Groups[1].Value}.{m.Groups[2].Value}");
    }

    private static double DpiScale()
    {
        var main = Application.Current?.MainWindow;
        return main != null ? VisualTreeHelper.GetDpi(main).DpiScaleX : 1.0;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Cover art cached in %LOCALAPPDATA%\Shazim\art (capped at ~60 MB).</summary>
internal static class DiskCache
{
    private static readonly string Dir = Shazim.Core.AppPaths.ArtDirectory;
    private static readonly System.Net.Http.HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly HashSet<string> Pending = new();
    private const long MaxBytes = 60L * 1024 * 1024;

    private static string PathFor(string url)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(url)));
        return System.IO.Path.Combine(Dir, hash + ".img");
    }

    public static bool TryGet(string url, out string file)
    {
        file = PathFor(url);
        return System.IO.File.Exists(file);
    }

    /// <summary>Downloads in the background for next time.</summary>
    public static void Fetch(string url)
    {
        lock (Pending) if (!Pending.Add(url)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
                System.IO.Directory.CreateDirectory(Dir);
                var file = PathFor(url);
                var tmp = file + ".tmp";
                await System.IO.File.WriteAllBytesAsync(tmp, bytes).ConfigureAwait(false);
                System.IO.File.Move(tmp, file, overwrite: true);
                Trim();
            }
            catch { /* offline or gone: the network URL is used instead */ }
            finally { lock (Pending) Pending.Remove(url); }
        });
    }

    private static void Trim()
    {
        var files = new System.IO.DirectoryInfo(Dir).GetFiles("*.img").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        long total = 0;
        foreach (var f in files)
        {
            total += f.Length;
            if (total > MaxBytes) { try { f.Delete(); } catch { } }
        }
    }
}

/// <summary>true → Visible. ConverterParameter "invert" reverses. Non-empty strings and non-null objects count as true.</summary>
public sealed class VisibleWhenConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool truthy = value switch
        {
            bool b => b,
            string s => !string.IsNullOrWhiteSpace(s),
            int i => i != 0,
            null => false,
            _ => true
        };
        if (parameter as string == "invert") truthy = !truthy;
        return truthy ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public static class Shell
{
    public const string RepositoryUrl = "https://github.com/painfullfeet/Shazim";
    public const string DonateUrl = "https://buymeacoffee.com/painfullfeet";

    /// <summary>Copies a short message with the link to Shazim. Clipboard busy: opens the page instead and returns false.</summary>
    public static bool ShareApp()
    {
        try { Clipboard.SetText(Loc.T("share.message") + " " + RepositoryUrl); return true; }
        catch { Open(RepositoryUrl); return false; }
    }

    /// <summary>Opens a web (or Spotify/Deezer app) link. Anything else is refused, see <see cref="Core.Security.LinkPolicy"/>.</summary>
    public static void Open(string? url)
    {
        var safe = Core.Security.LinkPolicy.Sanitize(url);
        if (safe == null) return;
        try { Process.Start(new ProcessStartInfo(safe) { UseShellExecute = true }); }
        catch { /* no handler registered for this URL */ }
    }

    /// <summary>
    /// Opens a platform link in its desktop app when installed (Spotify, Deezer, Apple Music or
    /// Cider) and the setting allows it; otherwise in the browser.
    /// </summary>
    public static void OpenPlatform(string? url)
    {
        bool apps = App.Current.Services.GetService(typeof(Shazim.App.SettingsService)) is Shazim.App.SettingsService s && s.GetSettings().General.OpenInApps;
        // Apple Music links go to Apple's own app (Microsoft Store), whatever else claims "music://".
        if (apps && AppleMusicPackage is { } family && Core.Security.LinkPolicy.Sanitize(url) is { } am &&
            Uri.TryCreate(am, UriKind.Absolute, out var amUri) && amUri.Host.Equals("music.apple.com", StringComparison.OrdinalIgnoreCase))
        {
            _ = LaunchInPackageAsync("music://music.apple.com" + amUri.PathAndQuery, family, am);
            return;
        }
        if (apps && Core.Security.LinkPolicy.Sanitize(url) is { } safe &&
            Core.Security.AppLinks.ToApp(safe, HasHandler) is { } app && Core.Security.AppLinks.IsAppLink(app))
        {
            try { Process.Start(new ProcessStartInfo(app) { UseShellExecute = true }); return; }
            catch { /* fall back to the browser */ }
        }
        Open(url);
    }

    /// <summary>Package family of Apple's Music app (Microsoft Store), or null when not installed.</summary>
    public static string? AppleMusicPackage => _appleMusic ??= FindAppleMusic() ?? "";
    private static string? _appleMusic;

    private static string? FindAppleMusic()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            var full = key?.GetSubKeyNames().FirstOrDefault(n => n.StartsWith("AppleInc.AppleMusicWin_", StringComparison.OrdinalIgnoreCase));
            if (full == null) return null;
            // "Name_Version_Arch_ResourceId_PublisherId" → family "Name_PublisherId"
            var parts = full.Split('_');
            return parts.Length >= 5 ? parts[0] + "_" + parts[^1] : null;
        }
        catch { return null; }
    }

    /// <summary>Opens a link in one given Store app; falls back to the browser link.</summary>
    private static async Task LaunchInPackageAsync(string appUri, string family, string fallback)
    {
        try
        {
            var ok = await Windows.System.Launcher.LaunchUriAsync(new Uri(appUri),
                new Windows.System.LauncherOptions { TargetApplicationPackageFamilyName = family });
            if (ok) return;
        }
        catch { }
        Open(fallback);
    }

    /// <summary>Cider (the Apple Music player) when installed: its program file, or null.</summary>
    public static string? CiderExe => _cider ??= FindCider() ?? "";
    private static string? _cider;

    private static string? FindCider()
    {
        foreach (var dir in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        })
        {
            var exe = Path.Combine(dir, "Cider", "Cider.exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }

    public static bool HasAppleMusic => !string.IsNullOrEmpty(AppleMusicPackage);
    public static bool HasCider => !string.IsNullOrEmpty(CiderExe);

    /// <summary>
    /// Opens Cider on the song. Cider has no link to a song from outside, so "Artist Title" is put
    /// on the clipboard to paste in its search (Ctrl+V).
    /// </summary>
    public static bool OpenInCider(Core.Models.Track track)
    {
        if (!HasCider) return false;
        try { Clipboard.SetText($"{track.Artist} {track.Title}"); } catch { }
        try
        {
            var psi = new ProcessStartInfo(CiderExe!) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(CiderExe!)! };
            Process.Start(psi);
            return true;
        }
        catch { return false; }
    }

    /// <summary>True when Windows knows an app for this link scheme (HKCR\scheme with "URL Protocol").</summary>
    public static bool HasHandler(string scheme)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(scheme);
            return key?.GetValue("URL Protocol") != null;
        }
        catch { return false; }
    }

    /// <summary>True when the user asked Windows to reduce animations.</summary>
    public static bool ReduceMotion => !SystemParameters.ClientAreaAnimation;
}
