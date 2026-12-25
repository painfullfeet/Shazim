using System.IO;
using System.Net;
using System.Net.Sockets;
using Shazim.App.Services;
using Xunit;

namespace Shazim.Tests;

/// <summary>The song fetched piece by piece, against a small server on this PC.</summary>
public sealed class WebAudioStreamTests : IDisposable
{
    private readonly byte[] _song = new byte[1_200_000];
    private readonly HttpListener _server = new();
    private readonly string _url;
    /// <summary>From this byte on, the server answers 403 (as YouTube does for some songs).</summary>
    private long _refusedFrom = long.MaxValue;

    public WebAudioStreamTests()
    {
        new Random(1).NextBytes(_song);
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        _url = $"http://localhost:{((IPEndPoint)free.LocalEndpoint).Port}/";
        free.Stop();
        _server.Prefixes.Add(_url);
        _server.Start();
        _ = Task.Run(ServeAsync);
    }

    private async Task ServeAsync()
    {
        while (_server.IsListening)
        {
            HttpListenerContext c;
            try { c = await _server.GetContextAsync(); } catch { return; }
            var range = c.Request.Headers["Range"]!["bytes=".Length..].Split('-').Select(long.Parse).ToArray();
            if (range[0] >= _refusedFrom) { c.Response.StatusCode = 403; c.Response.Close(); continue; }
            var end = Math.Min(range[1], _song.Length - 1);
            c.Response.StatusCode = 206;
            c.Response.Headers["Content-Range"] = $"bytes {range[0]}-{end}/{_song.Length}";
            c.Response.Close(_song[(int)range[0]..((int)end + 1)], false);
        }
    }

    public void Dispose() => _server.Close();

    [Fact]
    public async Task Jumps_read_the_right_bytes_and_the_whole_song_comes()
    {
        using var web = (await WebAudioStream.OpenAsync(_url))!;
        Assert.Equal(_song.Length, web.Length);
        var part = new byte[5000];
        web.Position = 1_000_000;
        await web.ReadExactlyAsync(part);
        Assert.Equal(_song[1_000_000..1_005_000], part);
        web.Position = 260_000; // across two pieces, one of them jumped over
        await web.ReadExactlyAsync(part);
        Assert.Equal(_song[260_000..265_000], part);
        Assert.Equal(_song, await web.Whole.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task A_refused_song_says_so_at_once_instead_of_going_silent()
    {
        _refusedFrom = 600_000;
        using var web = (await WebAudioStream.OpenAsync(_url))!;
        Assert.Null(await web.Whole.WaitAsync(TimeSpan.FromSeconds(5)));
        web.Position = 1_000_000;
        Assert.Throws<IOException>(() => web.Read(new byte[100], 0, 100));
    }
}
