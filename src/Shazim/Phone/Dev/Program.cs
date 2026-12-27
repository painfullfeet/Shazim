using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Kelzik;
using Shazim.Core.Services;

// ponytail: one page at a time, no sound (a clock plays); the microphone is the PC's.
System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture =
    new(args.Length > 0 ? args[0] : "fr-FR");
var device = new Desk();
var api = new Api(new AudioCaptureService(new FileLogger<AudioCaptureService>()), new Clock(), device);
var events = Channel.CreateUnbounded<string>();
api.Event += (name, data) => events.Writer.TryWrite(JsonSerializer.Serialize(new { ev = name, d = data }, Api.Json));
_ = Task.Run(async () => { while (true) { await Task.Delay(1000); api.Player.Tick(); } });

var server = new HttpListener();
server.Prefixes.Add("http://localhost:8787/");
server.Start();
Console.WriteLine("http://localhost:8787");
while (true) { var c = await server.GetContextAsync(); _ = Task.Run(() => AnswerAsync(c)); }

async Task AnswerAsync(HttpListenerContext c)
{
    try
    {
        var path = c.Request.Url!.AbsolutePath.TrimStart('/');
        byte[] body;
        if (path == "events") // the page waits here for the next event
        {
            var first = await events.Reader.ReadAsync();
            body = Encoding.UTF8.GetBytes(first);
        }
        else if (path == "import")
        {
            var file = Path.GetTempFileName();
            await using (var f = File.Create(file)) await c.Request.InputStream.CopyToAsync(f);
            body = JsonSerializer.SerializeToUtf8Bytes(await api.ImportAsync(file), Api.Json);
        }
        else if (path.StartsWith("api/"))
        {
            var a = (await JsonDocument.ParseAsync(c.Request.InputStream)).RootElement;
            try { body = JsonSerializer.SerializeToUtf8Bytes(new { r = await api.CallAsync(path[4..], a) }, Api.Json); }
            catch (Exception ex) { Console.WriteLine(ex); body = JsonSerializer.SerializeToUtf8Bytes(new { e = api.Explain(ex) }, Api.Json); }
        }
        else
        {
            // The page from the disk when it is there: no rebuild to see a change.
            var disk = Path.Combine(AppContext.BaseDirectory, "../../../../www", path.Length == 0 ? "index.html" : path);
            await using var s = File.Exists(disk) ? File.OpenRead(disk) : Api.Open(path);
            if (s == null) { c.Response.StatusCode = 404; c.Response.Close(); return; }
            c.Response.ContentType = Api.TypeOf(path) + (path.EndsWith(".ttf") || path.EndsWith(".png") ? "" : "; charset=utf-8");
            c.Response.Headers["Cache-Control"] = "no-store";
            using var m = new MemoryStream();
            await s.CopyToAsync(m);
            body = m.ToArray();
        }
        await c.Response.OutputStream.WriteAsync(body);
        c.Response.Close();
    }
    catch (Exception ex) { Console.WriteLine(ex.Message); try { c.Response.Abort(); } catch { } }
}

sealed class Desk : IDevice
{
    public Task<bool> AskMicrophoneAsync() => Task.FromResult(true);
    public void OpenLink(string url) => Console.WriteLine("open " + url);
    public void Share(string text) => Console.WriteLine("share " + text);
    public void KeepScreenOn(bool on) => Console.WriteLine("screen " + on);
    public void PickFile() => Console.WriteLine("pick");
    public void Minimize() => Console.WriteLine("minimize");
    public void FullScreen(bool on) => Console.WriteLine("full " + on);
    public string MusicFolder => Directory.CreateDirectory(Path.Combine(Shazim.Core.AppPaths.DataDirectory, "music")).FullName;
    public void FileAdded(string path) => Console.WriteLine("added " + path);
    public Task<List<Shazim.Core.Models.Track>?> MusicOnPhoneAsync() => Task.FromResult<List<Shazim.Core.Models.Track>?>(Enumerable.Range(1, 12)
        .Select(i => new Shazim.Core.Models.Track { Id = "phone:" + i, Title = "Morceau " + i, Artist = "Mon fichier", DurationMs = (150 + i * 13) * 1000, PreviewUrl = "content://test/" + i }).ToList());
}

/// <summary>Plays nothing: only the time passes.</summary>
sealed class Clock : IAudioEngine
{
#pragma warning disable CS0067
    public event Action? Ended;
    public event Action? Failed;
    public event Action<bool>? Waiting;
    public event Action<bool>? Interrupted;
#pragma warning restore CS0067
    private double _at, _speed = 1;
    private DateTime? _since;
    public double Position => _at + (_since is { } s ? (DateTime.UtcNow - s).TotalSeconds * _speed : 0);
    public double Duration => 0;
    public async void Play(string source, double startAt, double speed) { (_at, _speed, _since) = (startAt, speed, null); await Task.Delay(400); _since = DateTime.UtcNow; Waiting?.Invoke(false); }
    public void Pause() { _at = Position; _since = null; }
    public void Resume() => _since = DateTime.UtcNow;
    public void Seek(double seconds) { _at = seconds; if (_since != null) _since = DateTime.UtcNow; }
    public void SetSpeed(double speed) { _at = Position; if (_since != null) _since = DateTime.UtcNow; _speed = speed; }
    public void SetVolume(double volume) { }
    public void Stop() { _at = 0; _since = null; }
}
