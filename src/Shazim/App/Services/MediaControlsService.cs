using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using Windows.Media;
using Windows.Storage.Streams;
using Shazim.Core.Models;

namespace Shazim.App.Services;

/// <summary>
/// Connects the player to Windows' media controls (SystemMediaTransportControls): the keyboard's media keys
/// and headset buttons work from any application, and the Windows media flyout shows the cover, title and artist.
/// One instance, attached to the main window; every Windows callback is brought back to the UI thread.
/// </summary>
public sealed class MediaControlsService : IDisposable
{
    private static readonly Core.Logging.ILogger<MediaControlsService> Log = new Core.Services.FileLogger<MediaControlsService>();
    private readonly PlayerService _player;
    private SystemMediaTransportControls? _smtc;
    private Window? _window;
    private string? _shownTrackId;
    private string? _shownKey;

    /// <summary>What the flyout shows: redrawn when the title, artist or cover of the same song arrives later.</summary>
    private static string DisplayKey(Track t) => t.DisplayTitle + "\n" + t.DisplayArtist + "\n" + t.AlbumArtUrl;
    private double _lastTimelinePosition = -1;

    public MediaControlsService(PlayerService player) => _player = player;

    /// <summary>True once Windows owns the media keys: the window then leaves them alone (no double toggle).</summary>
    public bool IsActive => _smtc != null;

    /// <summary>Registers with Windows for this window. Safe to call once the window handle exists.</summary>
    public void Attach(Window window)
    {
        if (_smtc != null) return;
        try
        {
            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            _smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
        }
        catch (Exception ex)
        {
            // Older Windows builds or a missing media service: the in-window keys keep working.
            Log.LogWarning("Windows media controls unavailable: {Message}", ex.Message);
            _smtc = null;
            return;
        }
        _window = window;
        _smtc.IsEnabled = true;
        _smtc.ButtonPressed += OnButtonPressed;
        _smtc.PlaybackPositionChangeRequested += OnPositionRequested;
        _player.PropertyChanged += OnPlayerChanged;
        Refresh();
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerService.Current):
            case nameof(PlayerService.IsPlaying):
            case nameof(PlayerService.IsLoading):
            case nameof(PlayerService.HasPrevious):
            case nameof(PlayerService.Duration):
                Refresh();
                break;
            case nameof(PlayerService.Position):
                // The flyout extrapolates on its own: only tell it about jumps (seek, new song), not every tick.
                if (Math.Abs(_player.Position - _lastTimelinePosition) > 3) UpdateTimeline();
                else _lastTimelinePosition = _player.Position;
                break;
        }
    }

    private void Refresh()
    {
        if (_smtc == null) return;
        try
        {
            var track = _player.Current;
            _smtc.IsPlayEnabled = _smtc.IsPauseEnabled = track != null;
            _smtc.IsStopEnabled = track != null;
            // Next can still go somewhere at the end of the queue (autoplay, repeat): PlayerService.Next decides.
            _smtc.IsNextEnabled = track != null && !_player.IsRadio;
            _smtc.IsPreviousEnabled = track != null && !_player.IsRadio;
            _smtc.PlaybackStatus = track == null ? MediaPlaybackStatus.Closed
                : _player.IsLoading ? MediaPlaybackStatus.Changing
                : _player.IsPlaying ? MediaPlaybackStatus.Playing
                : MediaPlaybackStatus.Paused;
            if (track?.Id != _shownTrackId || track != null && DisplayKey(track) != _shownKey) ShowTrack(track);
            UpdateTimeline();
        }
        catch (Exception ex)
        {
            Log.LogWarning("Media controls update failed: {Message}", ex.Message);
        }
    }

    private void ShowTrack(Track? track)
    {
        if (_smtc == null) return;
        _shownTrackId = track?.Id;
        _shownKey = track == null ? null : DisplayKey(track);
        var updater = _smtc.DisplayUpdater;
        updater.ClearAll();
        if (track == null) { updater.Update(); return; }
        updater.Type = MediaPlaybackType.Music;
        updater.MusicProperties.Title = track.DisplayTitle;
        updater.MusicProperties.Artist = track.DisplayArtist;
        updater.MusicProperties.AlbumTitle = track.DisplayAlbum;
        if (ArtworkUri(track.AlbumArtUrl) is { } uri) updater.Thumbnail = RandomAccessStreamReference.CreateFromUri(uri);
        updater.Update();
    }

    /// <summary>Web covers and cached cover files; anything else is left out (no thumbnail rather than an error).</summary>
    internal static Uri? ArtworkUri(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        return uri.Scheme is "https" or "http" || (uri.IsFile && System.IO.File.Exists(uri.LocalPath)) ? uri : null;
    }

    private void UpdateTimeline()
    {
        if (_smtc == null) return;
        _lastTimelinePosition = _player.Position;
        double duration = _player.IsRadio || !double.IsFinite(_player.Duration) ? 0 : Math.Max(0, _player.Duration);
        double position = double.IsFinite(_player.Position) ? Math.Clamp(_player.Position, 0, duration) : 0;
        try
        {
            _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = TimeSpan.FromSeconds(position),
                MaxSeekTime = TimeSpan.FromSeconds(duration),
                EndTime = TimeSpan.FromSeconds(duration)
            });
        }
        catch (Exception ex)
        {
            Log.LogWarning("Media controls timeline update failed: {Message}", ex.Message);
        }
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        _window?.Dispatcher.BeginInvoke(() =>
        {
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play: _player.Resume(); break;
                case SystemMediaTransportControlsButton.Pause: _player.Pause(); break;
                case SystemMediaTransportControlsButton.Stop: _player.Pause(); break;
                case SystemMediaTransportControlsButton.Next: _player.Next(); break;
                case SystemMediaTransportControlsButton.Previous: _player.Previous(); break;
            }
        });
    }

    private void OnPositionRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        var seconds = args.RequestedPlaybackPosition.TotalSeconds;
        _window?.Dispatcher.BeginInvoke(() =>
        {
            if (_player.Duration > 0) _player.Seek(seconds / _player.Duration);
        });
    }

    public void Dispose()
    {
        if (_smtc == null) return;
        _player.PropertyChanged -= OnPlayerChanged;
        _smtc.ButtonPressed -= OnButtonPressed;
        _smtc.PlaybackPositionChangeRequested -= OnPositionRequested;
        try { _smtc.DisplayUpdater.ClearAll(); _smtc.DisplayUpdater.Update(); _smtc.IsEnabled = false; }
        catch (Exception ex) { Log.LogWarning("Media controls release failed: {Message}", ex.Message); }
        _smtc = null;
    }
}
