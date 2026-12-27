using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Shazim.App.Services;

/// <summary>
/// A song on the web, fetched piece by piece into memory (a few MB, usually complete within seconds) while it plays.
/// Windows' own web reader asks for the whole file in one go: YouTube then stops after a few seconds of sound, or
/// refuses. The piece the player needs is always asked first, so a jump forward does not wait for what lies between.
/// When the site refuses the song (HTTP 403), that is the answer: no other try, the official video player plays it.
/// </summary>
public sealed class WebAudioStream : Stream
{
    private const int Piece = 256 * 1024;
    /// <summary>Longest wait for a piece before the song counts as lost.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5), ConnectTimeout = TimeSpan.FromSeconds(8),
    }) { Timeout = Patience };

    private readonly string _url;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly byte[] _data;
    private readonly bool[] _have;
    private int _missing;
    private Exception? _error;
    private long _position;

    private WebAudioStream(string url, byte[] first, long length)
    {
        _url = url;
        _data = new byte[length];
        _have = new bool[(length + Piece - 1) / Piece];
        _missing = _have.Length;
        Store(0, first);
        _ = Task.Run(FetchAllAsync);
    }

    private readonly TaskCompletionSource<byte[]?> _whole = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The complete song, or null when the site refused or the network gave up.</summary>
    public Task<byte[]?> Whole => _whole.Task;

    /// <summary>Opens the song; null when the address does not serve pieces of a file of known size (a live radio).</summary>
    public static async Task<WebAudioStream?> OpenAsync(string url)
    {
        var (bytes, total) = await GetAsync(url, 0, Piece - 1, CancellationToken.None).ConfigureAwait(false);
        return total is > 0 and < 200_000_000 && bytes.Length == Math.Min(Piece, total) ? new WebAudioStream(url, bytes, total) : null;
    }

    private static async Task<(byte[] Bytes, long Total)> GetAsync(string url, long from, long to, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(from, to);
        using var r = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        if (r.StatusCode != HttpStatusCode.PartialContent || r.Content.Headers.ContentRange?.Length is not { } total) return (Array.Empty<byte>(), 0);
        return (await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), total);
    }

    private void Store(int piece, byte[] bytes)
    {
        lock (_lock)
        {
            if (_have[piece]) return;
            Array.Copy(bytes, 0, _data, (long)piece * Piece, bytes.Length);
            _have[piece] = true;
            _missing--;
            Monitor.PulseAll(_lock);
        }
        if (_missing == 0) _whole.TrySetResult(_data);
    }

    private async Task FetchAllAsync()
    {
        int failures = 0;
        while (!_stop.IsCancellationRequested)
        {
            int next;
            lock (_lock)
            {
                if (_missing == 0) return;
                // From where the player reads, then back to what was jumped over.
                int at = (int)Math.Min(_position / Piece, _have.Length - 1);
                next = Array.IndexOf(_have, false, at);
                if (next < 0) next = Array.IndexOf(_have, false);
            }
            long from = (long)next * Piece, to = Math.Min(from + Piece, _data.Length) - 1;
            try
            {
                var (bytes, _) = await GetAsync(_url, from, to, _stop.Token).ConfigureAwait(false);
                if (bytes.Length != to - from + 1) throw new HttpRequestException("Incomplete piece");
                Store(next, bytes);
                failures = 0;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
            {
                if (_stop.IsCancellationRequested) return;
                if (ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden } || ++failures >= 5)
                {
                    lock (_lock) { _error = ex; Monitor.PulseAll(_lock); }
                    _whole.TrySetResult(null);
                    return;
                }
                await Task.Delay(400 * failures).ConfigureAwait(false);
            }
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            count = (int)Math.Min(count, _data.Length - _position);
            if (count <= 0) return 0;
            var giveUp = DateTime.UtcNow + Patience;
            for (int piece = (int)(_position / Piece); piece <= (_position + count - 1) / Piece; piece++)
                while (!_have[piece])
                {
                    if (_error != null) throw new IOException("Song interrupted", _error);
                    if (_stop.IsCancellationRequested || DateTime.UtcNow > giveUp) throw new IOException("Song interrupted");
                    Monitor.Wait(_lock, 500);
                }
            Array.Copy(_data, _position, buffer, offset, count);
            _position += count;
            return count;
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        lock (_lock) return _position = Math.Clamp(origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _position + offset, _ => _data.Length + offset }, 0, _data.Length);
    }

    protected override void Dispose(bool disposing)
    {
        _stop.Cancel();
        _whole.TrySetResult(null);
        lock (_lock) Monitor.PulseAll(_lock);
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _data.Length;
    public override long Position { get { lock (_lock) return _position; } set => Seek(value, SeekOrigin.Begin); }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
