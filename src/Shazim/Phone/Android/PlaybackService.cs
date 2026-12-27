using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Media;
using Android.Media.Session;
using Android.OS;

namespace Kelzik;

/// <summary>Keeps the app alive while it plays with the screen off, and shows the controls on the lock screen and to headphones.</summary>
[Service(Name = "io.github.painfullfeet.kelzik.PlaybackService", Exported = false, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public sealed class PlaybackService : Service
{
    private const string Channel = "playback", Close = "close";
    /// <summary>Asked by the widgets too. Back and forward: another song, or 15 and 30 seconds inside an episode. Radio is followed by the station's id.</summary>
    public const string Toggle = "toggle", Back = "back", Forward = "forward", Podcast = "podcast", Radio = "radio:";
    private const int Id = 1;
    private MediaSession? _session;
    private Handler? _clock;
    private Bitmap? _art;
    private string _artOf = "";
    private int _startId;

    public static bool IsRunning { get; private set; }
    private static Playback Player => App.Current.Api.Player;

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        var api = App.Current.Api;
        ((NotificationManager)GetSystemService(NotificationService)!).CreateNotificationChannel(
            new NotificationChannel(Channel, api.TextOf("player.play_pause"), NotificationImportance.Low));
        _session = new MediaSession(this, "Kelzik") { Active = true };
        _session.SetCallback(new Buttons());
        Player.Changed += Refresh;
        _clock = new Handler(Looper.MainLooper!);
        _clock.PostDelayed(Tick, 1000);
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        (IsRunning, _startId) = (true, startId);
        // Android wants the notification within seconds of every start, even one that comes to stop.
        var notification = Draw();
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q) StartForeground(Id, notification, ForegroundService.TypeMediaPlayback);
        else StartForeground(Id, notification);
        switch (intent?.Action)
        {
            case Toggle: Player.Toggle(); break;
            case Back: Move(-1); break;
            case Forward: Move(1); break;
            case Podcast: App.Current.Api.ResumePodcast(); break;
            case Close: Player.Close(); break;
            case { } a when a.StartsWith(Radio, StringComparison.Ordinal):
                if (App.Current.Api.Favorites.Find(r => r.Id == a[Radio.Length..]) is { } station) App.Current.Api.PlayRadio(station);
                break;
        }
        if (Player.Current == null) Leave();
        return StartCommandResult.NotSticky;
    }

    private static void Move(int by)
    {
        if (Player.Kind == PlayKind.Music) Player.Next(by);
        else if (Player.Kind == PlayKind.Podcast) Player.Skip(by < 0 ? -Playback.Back : Playback.Forward);
    }

    private void Tick()
    {
        if (_clock == null) return;
        Player.Tick();
        _clock.PostDelayed(Tick, 1000);
    }

    private void Refresh()
    {
        if (Player.Current == null) { Leave(); return; }
        if (IsRunning) ((NotificationManager)GetSystemService(NotificationService)!).Notify(Id, Draw());
    }

    /// <summary>Something else may start right behind: then the newer start keeps the service.</summary>
    private void Leave()
    {
        IsRunning = false;
        StopForeground(StopForegroundFlags.Remove);
        StopSelf(_startId);
    }

    private Notification Draw()
    {
        var p = Player;
        bool podcast = p.Kind == PlayKind.Podcast, music = p.Kind == PlayKind.Music, moves = podcast || music;
        string title = p.Current?.DisplayTitle ?? "Kelzik", artist = p.Current?.DisplayArtist ?? "";
        LoadArt(p.Current?.AlbumArtUrl ?? "");

        var metadata = new MediaMetadata.Builder().PutString(MediaMetadata.MetadataKeyTitle, title)!.PutString(MediaMetadata.MetadataKeyArtist, artist)!;
        if (p.Kind != PlayKind.Radio && p.Duration > 0) metadata.PutLong(MediaMetadata.MetadataKeyDuration, (long)(p.Duration * 1000));
        if (_art != null) metadata.PutBitmap(MediaMetadata.MetadataKeyAlbumArt, _art);
        _session!.SetMetadata(metadata.Build());
        long actions = PlaybackState.ActionPlay | PlaybackState.ActionPause | PlaybackState.ActionPlayPause | PlaybackState.ActionStop;
        // "Previous" and "next" move inside an episode, as on the PC.
        if (moves) actions |= PlaybackState.ActionSkipToPrevious | PlaybackState.ActionSkipToNext;
        if (moves || p.Kind == PlayKind.Preview) actions |= PlaybackState.ActionSeekTo;
        var state = p.IsPlaying ? p.IsWaiting ? PlaybackStateCode.Buffering : PlaybackStateCode.Playing : PlaybackStateCode.Paused;
        _session.SetPlaybackState(new PlaybackState.Builder().SetActions(actions)!.SetState(state, (long)(p.Position * 1000), p.IsPlaying && !p.IsWaiting ? (float)p.Speed : 0)!.Build());

        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop), PendingIntentFlags.Immutable);
        var style = new Notification.MediaStyle().SetMediaSession(_session.SessionToken)!;
        var b = new Notification.Builder(this, Channel).SetSmallIcon(Resource.Drawable.glyph)!.SetContentTitle(title)!.SetContentText(artist)!
            .SetContentIntent(open)!.SetDeleteIntent(Order(Close))!.SetVisibility(NotificationVisibility.Public)!.SetOngoing(p.IsPlaying)!.SetShowWhen(false)!;
        if (_art != null) b.SetLargeIcon(_art);
        if (moves) b.AddAction(Button(music ? Android.Resource.Drawable.IcMediaPrevious : Android.Resource.Drawable.IcMediaRew, music ? GetString(Resource.String.back) : "−15 s", Back));
        b.AddAction(Button(p.IsPlaying ? Android.Resource.Drawable.IcMediaPause : Android.Resource.Drawable.IcMediaPlay, App.Current.Api.TextOf("player.play_pause"), Toggle));
        if (moves) { b.AddAction(Button(music ? Android.Resource.Drawable.IcMediaNext : Android.Resource.Drawable.IcMediaFf, music ? GetString(Resource.String.forward) : "+30 s", Forward)); style.SetShowActionsInCompactView(0, 1, 2); }
        else style.SetShowActionsInCompactView(0);
        return b.SetStyle(style)!.Build()!;
    }

    private PendingIntent Order(string action) =>
        PendingIntent.GetService(this, 0, new Intent(this, typeof(PlaybackService)).SetAction(action), PendingIntentFlags.Immutable)!;

    private Notification.Action Button(int icon, string text, string action) =>
        new Notification.Action.Builder(Android.Graphics.Drawables.Icon.CreateWithResource(this, icon), text, Order(action)).Build()!;

    private async void LoadArt(string url)
    {
        if (url == _artOf) return;
        (_artOf, _art) = (url, null);
        var art = await Pictures.LoadAsync(url, 800);
        if (_artOf != url || art == null || !IsRunning || Player.Current == null) return;
        _art = art;
        Refresh();
    }

    /// <summary>The app was swiped away: what plays goes on, what was paused ends.</summary>
    public override void OnTaskRemoved(Intent? rootIntent) { if (!Player.IsPlaying) Player.Close(); }

    public override void OnDestroy()
    {
        IsRunning = false;
        _clock = null;
        Player.Changed -= Refresh;
        Player.KeepPlace();
        _session?.Release();
        base.OnDestroy();
    }

    /// <summary>Lock screen, headphones, car.</summary>
    private sealed class Buttons : MediaSession.Callback
    {
        public override void OnPlay() { if (!Player.IsPlaying) Player.Toggle(); }
        public override void OnPause() { if (Player.IsPlaying) Player.Toggle(); }
        public override void OnStop() => Player.Close();
        public override void OnSkipToPrevious() => Move(-1);
        public override void OnSkipToNext() => Move(1);
        public override void OnSeekTo(long pos) => Player.Seek(pos / 1000.0);
    }
}
