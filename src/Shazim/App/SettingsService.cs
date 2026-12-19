using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shazim.Core.Interfaces;

namespace Shazim.App;

public class AppSettings
{
    public const int CurrentVersion = 5;

    public int Version { get; set; } = CurrentVersion;
    public AudioSettings Audio { get; set; } = new();
    public AutoShazamSettings AutoShazam { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public NotificationSettings Notifications { get; set; } = new();
    public GeneralSettings General { get; set; } = new();
    public UpdateSettings Updates { get; set; } = new();
    public WidgetSettings Widget { get; set; } = new();
    public LyricsSettings Lyrics { get; set; } = new();
    public PlayerSettings Player { get; set; } = new();
    public ConcertSettings Concerts { get; set; } = new();
    public RadioSettings Radio { get; set; } = new();
}

/// <summary>Radio page: the country of "Popular" and the view shown (list or globe).</summary>
public class RadioSettings
{
    /// <summary>Two-letter code chosen for "Popular"; empty = the country of Windows (France if unknown).</summary>
    public string Country { get; set; } = "";
    /// <summary>"list" or "globe".</summary>
    public string View { get; set; } = "list";
}

public class ConcertSettings
{
    /// <summary>The user's own Ticketmaster Discovery API key (free; only sent to Ticketmaster).</summary>
    public string TicketmasterKey { get; set; } = "";
    /// <summary>City where concerts are looked for ("" = the whole country).</summary>
    public string City { get; set; } = "";
    /// <summary>Two-letter country code ("" = the user's country).</summary>
    public string Country { get; set; } = "";
}

public static class NotificationStyle
{
    /// <summary>Small card drawn like the app, above the taskbar.</summary>
    public const string Popup = "popup";
    /// <summary>The usual Windows notification.</summary>
    public const string Windows = "windows";
    public const string None = "none";
}

public static class ThemeMode
{
    public const string Night = "nuit";
    public const string Midnight = "minuit";
    public const string Light = "clair";
    /// <summary>Light or dark, like Windows apps.</summary>
    public const string System = "systeme";
    /// <summary>Terminal look: ASCII logo, text background that moves with the beat.</summary>
    public const string Ascii = "ascii";
}

public class UpdateSettings
{
    /// <summary>Look for a new version on GitHub when the app starts (at most once a day).</summary>
    public bool AutoCheck { get; set; } = true;
    public DateTime? LastCheckUtc { get; set; }

    /// <summary>"Ignorer cette version": this version is not offered again.</summary>
    public string SkippedVersion { get; set; } = "";
}

public class WidgetSettings
{
    public double? Left { get; set; }
    public double? Top { get; set; }

    /// <summary>0.55 (see-through) .. 1 (opaque).</summary>
    public double Opacity { get; set; } = 1;
    public bool ShowLyrics { get; set; } = true;

    /// <summary>Lines of lyrics shown by the widget: 1 (current), 2 (+ next), 3 (previous, current, next).</summary>
    public int LyricLines { get; set; } = 2;
}

public class PlayerSettings
{
    /// <summary>The user's own YouTube Data API key (only sent to Google, to find the video of a track).</summary>
    public string YouTubeApiKey { get; set; } = "";
    public bool Shuffle { get; set; }
    /// <summary>"off", "all" or "one".</summary>
    public string Repeat { get; set; } = "off";
    /// <summary>Country of the Top tab in the Search page (two letters), "" = the user's country.</summary>
    public string ChartCountry { get; set; } = "";
    /// <summary>"For you": 0 = artists the user knows, 1 = mostly new artists.</summary>
    public double Discovery { get; set; } = 0.5;
    /// <summary>Artists never suggested in "For you" (added with "Don't suggest this artist").</summary>
    public List<string> BlockedArtists { get; set; } = new();
    /// <summary>Last searches typed in the Search page, newest first.</summary>
    public List<string> RecentSearches { get; set; } = new();

    /// <summary>When the list ends, keep playing similar tracks (∞).</summary>
    public bool Autoplay { get; set; } = true;
    public bool Crossfade { get; set; } = true;
    /// <summary>Crossfade length in seconds (1..12).</summary>
    public double CrossfadeSeconds { get; set; } = 5;
    /// <summary>DJ transitions: when both tempos are known and close, the crossfade lasts whole bars.</summary>
    public bool DjTransitions { get; set; } = true;
    /// <summary>Also fade when skipping to another track.</summary>
    public bool FadeOnSkip { get; set; } = true;
    /// <summary>Gapless: the next video is started right when the current one ends.</summary>
    public bool Gapless { get; set; } = true;
    /// <summary>Shows a speed button in the player (0.5x..2x, full songs only).</summary>
    public bool SpeedControl { get; set; }
    public double Speed { get; set; } = 1;
    /// <summary>Volume follows a curve (fine control at low levels) instead of a straight line.</summary>
    public bool ExponentialVolume { get; set; } = true;
    /// <summary>How much one mouse-wheel notch changes the volume (0.01..0.1).</summary>
    public double VolumeWheelStep { get; set; } = 0.05;

    /// <summary>Where full songs come from when the user has no file for them: "youtube" or "deezer".</summary>
    public string Source { get; set; } = "youtube";
    /// <summary>Full songs as audio streams through yt-dlp, in Shazim's own audio engine (EQ, output, crossfade, no ads).</summary>
    public bool UseYtDlp { get; set; } = true;
    /// <summary>Download ahead (recent Shazams, the next song at half of the current one) for instant playback.</summary>
    public bool Precache { get; set; } = true;
    /// <summary>Size limit of the downloaded songs, in MB (100..10000).</summary>
    public int CacheMaxMb { get; set; } = 1000;
    /// <summary>Each new Shazam is also saved as a music file in Documents\Shazim.</summary>
    public bool SaveShazams { get; set; }
    /// <summary>When YouTube has nothing: SoundCloud (tracks without DRM only).</summary>
    public bool SoundCloud { get; set; } = true;
    /// <summary>Play the user's own file first when one matches (best quality, all audio options).</summary>
    public bool UseLocalFiles { get; set; } = true;
    /// <summary>Folders searched for music files (empty: the Windows Music folder).</summary>
    public List<string> MusicFolders { get; set; } = new();
    /// <summary>Output device for files and previews (Windows device id), "" = default device.</summary>
    public string OutputDevice { get; set; } = "";
    /// <summary>Listening mode (equaliser preset) for files, see EqPreset.</summary>
    public string Equalizer { get; set; } = "flat";

    /// <summary>The ten sliders of the "custom" equaliser, in dB (32 Hz … 16 kHz).</summary>
    public List<double> EqBands { get; set; } = new();
    /// <summary>Same loudness for every file (ReplayGain tag, or measured once).</summary>
    public bool Normalize { get; set; } = true;

    /// <summary>At start, show the last song played (paused at the same spot) with its queue.</summary>
    public bool ResumeOnStart { get; set; } = true;
}

public class LyricsSettings
{
    /// <summary>Look up synced lyrics on LRCLIB for identified tracks.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Lyrics source: "auto" (LRCLIB + lyrics.ovh), "best" (+ NetEase), "lrclib", "netease".</summary>
    public string Provider { get; set; } = "auto";

    /// <summary>Word-by-word karaoke when available (timings from NetEase, unofficial; only artist and title are sent).</summary>
    public bool WordByWord { get; set; } = true;

    public static readonly string[] Sizes = { "small", "normal", "large", "huge" };
    public static readonly string[] Alignments = { "left", "center" };

    /// <summary>Text size of the lyrics: "small", "normal", "large", "huge".</summary>
    public string Size { get; set; } = "normal";

    /// <summary>"left" or "center".</summary>
    public string Align { get; set; } = "left";

    public static readonly string[] ExtraModes = { "none", "translation", "romanization", "both" };

    /// <summary>
    /// Under each line: "none", "translation" (into the app's language), "romanization" (Latin letters for
    /// Japanese, Korean…) or "both". Uses Google Translate (sends the lyrics text), so off by default.
    /// </summary>
    public string Extras { get; set; } = "none";

    /// <summary>Show the line being sung over every window, low on the screen like subtitles.</summary>
    public bool Desktop { get; set; }
}

public static class ButtonEffect
{
    /// <summary>Smooth layered aura following the spectrum, logo pulsing on the beat.</summary>
    public const string Aura = "aura";
    /// <summary>Only the logo, pulsing on the beat.</summary>
    public const string Pulse = "pulse";
    /// <summary>Concentric rings rippling with the spectrum.</summary>
    public const string Waves = "waves";
    /// <summary>Sparks thrown out on every beat.</summary>
    public const string Particles = "particles";
    /// <summary>Glowing tube and spinning arcs.</summary>
    public const string Neon = "neon";
    public const string Off = "off";

    public static readonly string[] All = { Aura, Pulse, Waves, Particles, Neon, Off };
}

public static class AudioSource
{
    public const string Pc = "pc";
    public const string Mic = "mic";
    public const string Both = "both";
}

public class AudioSettings
{
    /// <summary>What to listen to: "pc" (what the PC plays), "mic" (the room) or "both".</summary>
    public string Source { get; set; } = AudioSource.Pc;

    /// <summary>"default" or "out:{endpoint id}".</summary>
    public string OutputDeviceId { get; set; } = AudioDevice.DefaultId;

    /// <summary>"in:default" or "in:{endpoint id}".</summary>
    public string MicDeviceId { get; set; } = AudioDevice.DefaultMicId;

    /// <summary>Maximum listening time for an identification.</summary>
    public int CaptureDurationMs { get; set; } = 12000;

    /// <summary>Legacy single-device setting (v1-v3), read once for migration.</summary>
    [JsonPropertyName("deviceId")]
    public string? LegacyDeviceId { get; set; }

    /// <summary>Sources to open for the current mode.</summary>
    public IReadOnlyList<string> DeviceIds() => Source switch
    {
        AudioSource.Mic => new[] { MicDeviceId },
        AudioSource.Both => new[] { OutputDeviceId, MicDeviceId },
        _ => new[] { OutputDeviceId }
    };
}

public class AutoShazamSettings
{
    public bool Enabled { get; set; }
    public int IntervalMs { get; set; } = 30000;
    public int CaptureDurationMs { get; set; } = 12000;
    public int DuplicateWindowMinutes { get; set; } = 15;

    /// <summary>Turn Auto Shazim on every time the app starts.</summary>
    public bool AutoStart { get; set; }
}

public class HotkeySettings
{
    public bool Enabled { get; set; } = true;
    public string Identify { get; set; } = "Ctrl+Shift+S";
    public string ToggleAuto { get; set; } = "Ctrl+Shift+A";
}

public class NotificationSettings
{
    /// <summary>False when <see cref="Style"/> is "none" (kept for older versions of the file).</summary>
    public bool Enabled { get; set; } = true;
    public bool AutoOnly { get; set; }

    /// <summary>See NotificationStyle.</summary>
    public string Style { get; set; } = NotificationStyle.Popup;

    /// <summary>Windows plays its notification sound.</summary>
    public bool Sound { get; set; } = true;

    /// <summary>Tell when an artist of the library releases something new (checked once a day on Deezer).</summary>
    public bool NewReleases { get; set; } = true;
}

public class GeneralSettings
{
    /// <summary>Platform buttons open the installed app (Spotify, Deezer, Apple Music or Cider) instead of the browser.</summary>
    public bool OpenInApps { get; set; } = true;

    /// <summary>Closing the window keeps the app running in the notification area.</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>Show the song playing in Shazim on the user's Discord profile (local Discord app only).</summary>
    public bool DiscordStatus { get; set; }
    public bool StartWithWindows { get; set; }

    /// <summary>When launched with Windows, start hidden in the notification area.</summary>
    public bool StartMinimized { get; set; } = true;

    /// <summary>How the big button reacts to the music playing on the PC (see ButtonEffect).</summary>
    public string ButtonEffect { get; set; } = global::Shazim.App.ButtonEffect.Aura;

    /// <summary>Easter egg (7 clicks on the About logo): colours cycle, effects get bigger.</summary>
    public bool RainbowMode { get; set; }

    /// <summary>Earlier on/off switch, read once for migration.</summary>
    [JsonPropertyName("reactiveButton")]
    public bool? LegacyReactiveButton { get; set; }

    /// <summary>Volume of the 30-second previews, 0..1. Starts low.</summary>
    public double PreviewVolume { get; set; } = 0.25;

    /// <summary>Icons-only sidebar, so pages get the full width.</summary>
    public bool SidebarCollapsed { get; set; }

    /// <summary>UI language code ("fr", "en", "es", "de"); empty = Windows language.</summary>
    public string Language { get; set; } = "";

    /// <summary>Accent colour key (see ThemeService), or "custom" for <see cref="CustomAccent"/>.</summary>
    public string Accent { get; set; } = "rouge";

    /// <summary>Colour picked by the user, "#RRGGBB".</summary>
    public string CustomAccent { get; set; } = "#FF4F7E";

    /// <summary>See ThemeMode.</summary>
    public string Theme { get; set; } = ThemeMode.Night;
}

/// <summary>Loads and saves %LOCALAPPDATA%\Shazim\settings.json.</summary>
public class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _settingsPath;
    private readonly object _lock = new();
    private AppSettings _settings = new();

    public SettingsService() : this(Shazim.Core.AppPaths.SettingsFile)
    {
    }

    public SettingsService(string settingsPath)
    {
        _settingsPath = settingsPath;
        _settings = Load();
    }

    public string SettingsPath => _settingsPath;

    /// <summary>Raised after <see cref="Save"/>.</summary>
    public event EventHandler? Saved;

    public AppSettings GetSettings() => _settings;

    public void Save()
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            var tmp = _settingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_settings, JsonOptions));
            File.Move(tmp, _settingsPath, overwrite: true);
        }
        Saved?.Invoke(this, EventArgs.Empty);
    }

    private AppSettings Load()
    {
        if (!File.Exists(_settingsPath))
            return new AppSettings();

        try
        {
            var json = File.ReadAllText(_settingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            bool rewrite = false;
            using (var doc = JsonDocument.Parse(json))
            {
                if (!Has(doc.RootElement, "version")) settings.Version = 1; // files written before versioning
                // Earlier versions kept API keys for other services: drop that section from disk.
                if (Has(doc.RootElement, "recognition")) rewrite = true;
            }

            rewrite |= settings.Version < AppSettings.CurrentVersion;
            Migrate(settings);
            Normalize(settings);
            _settings = settings;
            if (rewrite) Save();
            return settings;
        }
        catch (Exception)
        {
            // A corrupt file must not prevent the app from starting; keep a copy for inspection.
            try { File.Copy(_settingsPath, _settingsPath + ".corrupt", overwrite: true); } catch { }
            return new AppSettings();
        }
    }

    private static bool Has(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object &&
        e.EnumerateObject().Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private static void Migrate(AppSettings s)
    {
        if (s.Version < 2)
        {
            if (s.Audio.CaptureDurationMs < 12000) s.Audio.CaptureDurationMs = 12000;
            if (s.AutoShazam.CaptureDurationMs < 12000) s.AutoShazam.CaptureDurationMs = 12000;
            // Older builds saved "enabled" permanently; only AutoStart should survive restarts.
            s.AutoShazam.Enabled = false;
        }

        // v4: one device became "source + output + microphone".
        if (!string.IsNullOrWhiteSpace(s.Audio.LegacyDeviceId))
        {
            var id = s.Audio.LegacyDeviceId!;
            if (id.StartsWith("in:", StringComparison.Ordinal))
            {
                s.Audio.Source = AudioSource.Mic;
                s.Audio.MicDeviceId = id;
            }
            else
            {
                s.Audio.Source = AudioSource.Pc;
                s.Audio.OutputDeviceId = id == AudioDevice.DefaultId || id.StartsWith("out:", StringComparison.Ordinal) ? id : "out:" + id;
            }
        }
        s.Audio.LegacyDeviceId = null;
        if (s.General.LegacyReactiveButton == false) s.General.ButtonEffect = ButtonEffect.Off;
        s.General.LegacyReactiveButton = null;

        // v5: notifications got a style; "off" became the "none" style.
        if (s.Version < 5 && s.Notifications is { Enabled: false }) s.Notifications.Style = NotificationStyle.None;
        s.Version = AppSettings.CurrentVersion;
    }

    private static void Normalize(AppSettings s)
    {
        s.Audio ??= new();
        s.AutoShazam ??= new();
        s.Hotkeys ??= new();
        s.Notifications ??= new();
        s.General ??= new();
        s.Updates ??= new();
        s.Widget ??= new();
        s.Lyrics ??= new();
        s.Player ??= new();
        s.Player.Discovery = double.IsNaN(s.Player.Discovery) ? 0.5 : Math.Clamp(s.Player.Discovery, 0, 1);
        s.Player.BlockedArtists = (s.Player.BlockedArtists ?? new()).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(500).ToList();
        s.Concerts ??= new();
        s.Concerts.TicketmasterKey = (s.Concerts.TicketmasterKey ?? "").Trim();
        s.Concerts.City = (s.Concerts.City ?? "").Trim();
        s.Concerts.Country = (s.Concerts.Country ?? "").Trim().ToUpperInvariant() is { Length: 2 } cc && cc.All(char.IsAsciiLetter) ? cc : "";
        s.Player.YouTubeApiKey = (s.Player.YouTubeApiKey ?? "").Trim();
        s.Player.RecentSearches = (s.Player.RecentSearches ?? new()).Where(q => !string.IsNullOrWhiteSpace(q)).Take(8).ToList();
        if (s.Player.Repeat is not ("off" or "all" or "one")) s.Player.Repeat = "off";
        s.Player.CrossfadeSeconds = Math.Clamp(double.IsFinite(s.Player.CrossfadeSeconds) ? s.Player.CrossfadeSeconds : 5, 1, 12);
        s.Player.Speed = Math.Clamp(double.IsFinite(s.Player.Speed) ? s.Player.Speed : 1, 0.5, 2);
        s.Player.Source = "youtube"; // Deezer needs a sign-in for full songs: no longer offered
        s.Player.MusicFolders = (s.Player.MusicFolders ?? new()).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
        s.Player.OutputDevice ??= "";
        s.Player.CacheMaxMb = Math.Clamp(s.Player.CacheMaxMb, 100, 10000);
        if (Array.IndexOf(Services.EqPreset.All, s.Player.Equalizer) < 0) s.Player.Equalizer = Services.EqPreset.Flat;
        s.Player.EqBands = Core.Audio.GraphicEq.Normalize(s.Player.EqBands).ToList();
        if (Array.IndexOf(Core.Lyrics.LyricsService.Providers.All, s.Lyrics.Provider) < 0) s.Lyrics.Provider = Core.Lyrics.LyricsService.Providers.Auto;
        s.Player.VolumeWheelStep = Math.Clamp(double.IsFinite(s.Player.VolumeWheelStep) ? s.Player.VolumeWheelStep : 0.05, 0.01, 0.1);
        s.Updates.SkippedVersion ??= "";
        if (s.Notifications.Style is not (NotificationStyle.Popup or NotificationStyle.Windows or NotificationStyle.None)) s.Notifications.Style = NotificationStyle.Popup;
        s.Notifications.Enabled = s.Notifications.Style != NotificationStyle.None;
        if (s.General.Theme is not (ThemeMode.Night or ThemeMode.Midnight or ThemeMode.Light or ThemeMode.System or ThemeMode.Ascii)) s.General.Theme = ThemeMode.Night;
        if (Services.ThemeService.ParseHex(s.General.CustomAccent) == null) s.General.CustomAccent = "#FF4F7E";
        if (Array.IndexOf(LyricsSettings.Sizes, s.Lyrics.Size) < 0) s.Lyrics.Size = "normal";
        if (Array.IndexOf(LyricsSettings.Alignments, s.Lyrics.Align) < 0) s.Lyrics.Align = "left";
        if (Array.IndexOf(LyricsSettings.ExtraModes, s.Lyrics.Extras) < 0) s.Lyrics.Extras = "none";
        s.Widget.LyricLines = Math.Clamp(s.Widget.LyricLines, 1, 3);
        s.Widget.Opacity = Math.Clamp(double.IsFinite(s.Widget.Opacity) ? s.Widget.Opacity : 1, 0.55, 1);
        if (s.Audio.Source is not (AudioSource.Pc or AudioSource.Mic or AudioSource.Both)) s.Audio.Source = AudioSource.Pc;
        if (string.IsNullOrWhiteSpace(s.Audio.OutputDeviceId)) s.Audio.OutputDeviceId = AudioDevice.DefaultId;
        if (string.IsNullOrWhiteSpace(s.Audio.MicDeviceId)) s.Audio.MicDeviceId = AudioDevice.DefaultMicId;
        if (string.IsNullOrWhiteSpace(s.General.Accent)) s.General.Accent = "rouge";
        s.Audio.CaptureDurationMs = Math.Clamp(s.Audio.CaptureDurationMs, 4000, 20000);
        s.AutoShazam.CaptureDurationMs = Math.Clamp(s.AutoShazam.CaptureDurationMs, 4000, 20000);
        s.AutoShazam.IntervalMs = Math.Clamp(s.AutoShazam.IntervalMs, 5000, 3_600_000);
        s.AutoShazam.DuplicateWindowMinutes = Math.Clamp(s.AutoShazam.DuplicateWindowMinutes, 1, 1440);
        s.General.PreviewVolume = Math.Clamp(s.General.PreviewVolume, 0, 1);
        if (Array.IndexOf(ButtonEffect.All, s.General.ButtonEffect) < 0) s.General.ButtonEffect = ButtonEffect.Aura;
        s.Radio ??= new();
        s.Radio.Country = (s.Radio.Country ?? "").Trim().ToUpperInvariant() is { Length: 2 } rc && rc.All(char.IsAsciiLetterUpper) ? rc : "";
        if (s.Radio.View is not ("list" or "globe")) s.Radio.View = "list";
    }
}
