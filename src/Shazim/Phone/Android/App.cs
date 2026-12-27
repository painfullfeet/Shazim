using Android.App;
using Android.Content;
using Android.Runtime;
using Shazim.Core.Services;

namespace Kelzik;

/// <summary>Holds what lives as long as the app does, with or without its screen: a podcast goes on when the page is gone.</summary>
[Application]
public sealed class App : Application
{
    public static App Current { get; private set; } = null!;
    public Api Api { get; private set; } = null!;
    public Phone Phone { get; private set; } = null!;

    public App(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

    public override void OnCreate()
    {
        base.OnCreate();
        Current = this;
        Environment.SetEnvironmentVariable("SHAZIM_DATA_DIR", FilesDir!.AbsolutePath); // before anything reads AppPaths
        var log = new FileLogger<App>();
        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => log.LogError(e.Exception, "Unhandled exception");
        TaskScheduler.UnobservedTaskException += (_, e) => { log.LogError(e.Exception, "Unobserved task exception"); e.SetObserved(); };
        Phone = new Phone();
        var engine = new Engine(this);
        Api = new Api(new Microphone(), engine, Phone);
        Api.Player.Changed += () =>
        {
            if (Api.Player.Current != null && !PlaybackService.IsRunning) StartForegroundService(new Intent(this, typeof(PlaybackService)));
            Widget.Refresh<PlayerWidget>();
            Widget.Refresh<PodcastWidget>();
        };
        Api.Event += (name, _) => { if (name == "radios") Widget.Refresh<RadiosWidget>(); };
        // The app may have been killed while it played: the widgets still said so.
        Widget.Refresh<PlayerWidget>();
        Widget.Refresh<PodcastWidget>();
    }
}

/// <summary>What the page asks the phone: answered by the screen in front, if there is one.</summary>
public sealed class Phone : IDevice
{
    public MainActivity? Screen { get; set; }
    public Task<bool> AskMicrophoneAsync() => Screen?.AskMicrophoneAsync() ?? Task.FromResult(false);
    public void OpenLink(string url) => Screen?.OpenLink(url);
    public void Share(string text) => Screen?.Share(text);
    public void KeepScreenOn(bool on) => Screen?.KeepScreenOn(on);
    public void PickFile() => Screen?.PickFile();
    public void Minimize() => Screen?.MoveTaskToBack(true);
    public void FullScreen(bool on) => Screen?.FullScreen(on);

    /// <summary>Android/media/(the app's id): the phone's file app and other players see it, and it needs no permission.</summary>
    public string MusicFolder => (App.Current.GetExternalMediaDirs()?.FirstOrDefault(d => d != null) ?? App.Current.FilesDir!).AbsolutePath;
    public void FileAdded(string path) => Android.Media.MediaScannerConnection.ScanFile(App.Current, new[] { path }, null, null);

    public async Task<List<Shazim.Core.Models.Track>?> MusicOnPhoneAsync()
    {
        if (Screen == null || !await Screen.AskMusicAsync()) return null;
        return await Task.Run(() =>
        {
            var list = new List<Shazim.Core.Models.Track>();
            var all = Android.Provider.MediaStore.Audio.Media.ExternalContentUri!;
            using var c = App.Current.ContentResolver!.Query(all, new[] { "_id", "title", "artist", "album", "duration" }, "is_music != 0", null, "title COLLATE NOCASE");
            while (c?.MoveToNext() == true)
            {
                string Text(int i) => c.GetString(i) is { } s && s != "<unknown>" ? s : "";
                list.Add(new()
                {
                    Id = Shazim.Core.Catalog.FreeMusicService.Phone + c.GetLong(0), Title = Text(1), Artist = Text(2), Album = Text(3), DurationMs = c.GetLong(4),
                    Source = "phone", PreviewUrl = ContentUris.WithAppendedId(all, c.GetLong(0)).ToString()!,
                });
            }
            return (List<Shazim.Core.Models.Track>?)list;
        });
    }
}
