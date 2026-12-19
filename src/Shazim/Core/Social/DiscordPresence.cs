using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shazim.Core.Logging;

namespace Shazim.Core.Social;

/// <summary>What Discord shows under the user's name: "Listening to Shazim" with the song.</summary>
public sealed record DiscordActivity(string Title, string Artist, string Album, string? ArtworkUrl, DateTime? StartUtc, DateTime? EndUtc);

/// <summary>
/// Discord Rich Presence over the local IPC pipe of the Discord app (no library, no network):
/// handshake with the application id, then SET_ACTIVITY frames. Silent when Discord is closed.
/// The application id is public (Discord shows it to everyone); no secret is involved.
/// </summary>
public sealed class DiscordPresence : IDisposable
{
    /// <summary>Shazim's application on Discord's developer portal.</summary>
    public const string ApplicationId = "1583968943544995911";

    private enum Op { Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4 }

    private readonly ILogger<DiscordPresence> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private DateTime _nextTryUtc;

    public DiscordPresence(ILogger<DiscordPresence> logger) => _logger = logger;

    /// <summary>Shows the song, or clears the status with null. Never throws.</summary>
    public async Task SetAsync(DiscordActivity? activity, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedAsync(ct).ConfigureAwait(false)) return;
            var frame = Command(activity, Environment.ProcessId, Guid.NewGuid().ToString("N"));
            await WriteAsync(_pipe!, Op.Frame, frame, ct).ConfigureAwait(false);
            await ReadAsync(_pipe!, ct).ConfigureAwait(false); // Discord answers each command
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException or InvalidOperationException or JsonException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogInformation("Discord status not updated: {Message}", ex.Message);
            Disconnect();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> EnsureConnectedAsync(CancellationToken ct)
    {
        if (_pipe is { IsConnected: true }) return true;
        if (DateTime.UtcNow < _nextTryUtc) return false;
        _nextTryUtc = DateTime.UtcNow.AddSeconds(30); // Discord closed: don't knock at every song change
        for (int i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(150, ct).ConfigureAwait(false);
                await WriteAsync(pipe, Op.Handshake, Handshake(ApplicationId), ct).ConfigureAwait(false);
                var (op, _) = await ReadAsync(pipe, ct).ConfigureAwait(false);
                if (op != (int)Op.Frame) { pipe.Dispose(); continue; }
                _pipe = pipe;
                return true;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or JsonException or InvalidOperationException ||
                                       ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                pipe.Dispose();
            }
        }
        return false;
    }

    private void Disconnect()
    {
        try { _pipe?.Dispose(); } catch (IOException) { }
        _pipe = null;
    }

    public void Dispose()
    {
        Disconnect();
        _gate.Dispose();
    }

    // ===== Wire format (public for tests) =====

    public static string Handshake(string clientId) => new JsonObject { ["v"] = 1, ["client_id"] = clientId }.ToJsonString();

    /// <summary>The SET_ACTIVITY command: "Listening to" (type 2), title, artist, album art and the time bar.</summary>
    public static string Command(DiscordActivity? a, int pid, string nonce)
    {
        JsonNode? activity = null;
        if (a != null)
        {
            var obj = new JsonObject
            {
                ["type"] = 2,
                ["details"] = Clip(a.Title),
                ["state"] = Clip(a.Artist),
            };
            if (a.StartUtc is { } start)
            {
                var ts = new JsonObject { ["start"] = new DateTimeOffset(DateTime.SpecifyKind(start, DateTimeKind.Utc)).ToUnixTimeMilliseconds() };
                if (a.EndUtc is { } end && end > start) ts["end"] = new DateTimeOffset(DateTime.SpecifyKind(end, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
                obj["timestamps"] = ts;
            }
            var assets = new JsonObject();
            if (!string.IsNullOrWhiteSpace(a.ArtworkUrl) && a.ArtworkUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && a.ArtworkUrl.Length <= 256)
                assets["large_image"] = a.ArtworkUrl;
            if (!string.IsNullOrWhiteSpace(a.Album)) assets["large_text"] = Clip(a.Album);
            if (assets.Count > 0) obj["assets"] = assets;
            activity = obj;
        }
        return new JsonObject
        {
            ["cmd"] = "SET_ACTIVITY",
            ["args"] = new JsonObject { ["pid"] = pid, ["activity"] = activity },
            ["nonce"] = nonce
        }.ToJsonString();
    }

    /// <summary>Discord wants 2 to 128 characters.</summary>
    private static string Clip(string s)
    {
        s = (s ?? "").Trim();
        if (s.Length < 2) s = s.PadRight(2, ' ');
        return s.Length > 128 ? s[..127] + "…" : s;
    }

    public static byte[] Encode(int op, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0), op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        return frame;
    }

    private static async Task WriteAsync(Stream pipe, Op op, string json, CancellationToken ct)
    {
        await pipe.WriteAsync(Encode((int)op, json), ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<(int Op, string Json)> ReadAsync(Stream pipe, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var header = new byte[8];
        await pipe.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
        int op = BinaryPrimitives.ReadInt32LittleEndian(header);
        int len = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (len is < 0 or > 1 << 20) throw new InvalidOperationException("Bad Discord frame");
        var body = new byte[len];
        await pipe.ReadExactlyAsync(body, timeout.Token).ConfigureAwait(false);
        return (op, Encoding.UTF8.GetString(body));
    }
}
