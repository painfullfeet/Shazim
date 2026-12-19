using System.Windows.Threading;
using Shazim.Core.Player;

namespace Shazim.App.Services;

/// <summary>Sleep timer of the player: fades the music out and pauses it, after a delay or at the end of the song. UI thread.</summary>
public sealed class SleepTimerService
{
    private readonly PlayerService _player;
    private readonly SleepTimer _timer = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _fading;

    public SleepTimerService(PlayerService player)
    {
        _player = player;
        _tick.Tick += (_, _) => Tick();
        _player.StoppedAfterTrack += (_, _) => { _timer.Cancel(); Changed?.Invoke(this, EventArgs.Empty); };
    }

    /// <summary>Raised when the timer is set, counts down (every second) or ends.</summary>
    public event EventHandler? Changed;

    public bool IsActive => _timer.IsActive;
    public bool EndOfTrack => _timer.EndOfTrack;
    public TimeSpan? Remaining => _timer.Remaining(DateTime.UtcNow);

    public void StartMinutes(int minutes)
    {
        StopFade();
        _player.StopAfterCurrent = false;
        _timer.StartMinutes(minutes, DateTime.UtcNow);
        _tick.Start();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void StartEndOfTrack()
    {
        StopFade();
        _tick.Stop();
        _timer.StartEndOfTrack();
        _player.StopAfterCurrent = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Cancel()
    {
        StopFade();
        _tick.Stop();
        _timer.Cancel();
        _player.StopAfterCurrent = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        if (_timer.IsDue(now))
        {
            _tick.Stop();
            _timer.Cancel();
            if (_player.IsPlaying) _player.Pause();
            StopFade();
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }
        double volume = _timer.VolumeAt(now);
        if (volume < 1 && _player.IsPlaying) { _player.SetFade(volume); _fading = true; }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void StopFade()
    {
        if (!_fading) return;
        _fading = false;
        _player.ApplyVolume();
    }
}
