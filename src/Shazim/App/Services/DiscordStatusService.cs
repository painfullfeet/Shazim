using System.Windows.Threading;
using Shazim.Core.Social;

namespace Shazim.App.Services;

/// <summary>
/// Shows the song playing in Shazim on the user's Discord profile ("Listening to Shazim"), when the
/// setting is on. Cleared on pause, stop or when turned off. UI thread.
/// </summary>
public sealed class DiscordStatusService
{
    private readonly SettingsService _settings;
    private readonly PlayerService _player;
    private readonly DiscordPresence _discord;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly DispatcherTimer _drift = new() { Interval = TimeSpan.FromSeconds(5) };
    private DateTime? _shownStartUtc;
    private bool _shown;

    public DiscordStatusService(SettingsService settings, PlayerService player, DiscordPresence discord)
    {
        _settings = settings;
        _player = player;
        _discord = discord;
        _debounce.Tick += (_, _) => { _debounce.Stop(); Push(); };
        // A seek moves the song's start: follow it (Discord allows a few updates a minute).
        _drift.Tick += (_, _) =>
        {
            if (_shownStartUtc is { } start && _player.IsPlaying && Math.Abs((StartUtc() - start).TotalSeconds) > 3) Schedule();
        };
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.Current) or nameof(PlayerService.IsPlaying) or nameof(PlayerService.Duration) or nameof(PlayerService.IsLoading))
                Schedule();
        };
        _settings.Saved += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Schedule);
    }

    private bool Enabled => _settings.GetSettings().General.DiscordStatus;

    /// <summary>Called once at start.</summary>
    public void Start()
    {
        _drift.Start();
        Schedule();
    }

    private void Schedule()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private DateTime StartUtc() => DateTime.UtcNow - TimeSpan.FromSeconds(Math.Max(0, _player.Position));

    private void Push()
    {
        var track = _player.Current;
        bool show = Enabled && track != null && _player.IsPlaying && !_player.IsLoading;
        if (!show)
        {
            _shownStartUtc = null;
            if (_shown) { _shown = false; _ = _discord.SetAsync(null); }
            return;
        }
        var start = StartUtc();
        DateTime? end = !_player.IsRadio && _player.Duration > 0 ? start.AddSeconds(_player.Duration / Math.Max(0.5, _player.Speed)) : null;
        var activity = new DiscordActivity(track!.DisplayTitle, _player.IsRadio ? Infrastructure.Loc.T("discord.radio") : track.DisplayArtist,
            track.Album ?? "", track.HasArtwork ? track.AlbumArtUrl : null, _player.IsRadio ? null : start, end);
        _shownStartUtc = _player.IsRadio ? null : start;
        _shown = true;
        _ = _discord.SetAsync(activity);
    }
}
