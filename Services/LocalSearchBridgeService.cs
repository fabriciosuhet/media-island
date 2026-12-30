using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MediaIsland.Models;

namespace MediaIsland.Services;

public sealed record BridgeCommand(
    long Id,
    string Type,
    string Query,
    string TrackHref,
    int Index,
    string Title,
    double SeekRatio,
    double VolumeLevel,
    DateTime CreatedUtc);

public sealed record SearchResponse(bool ExtensionConnected, IReadOnlyList<SearchResultItem> Items, string? ErrorMessage = null);

/// <summary>
/// Lightweight localhost HTTP bridge (127.0.0.1:47621) using TcpListener.
/// Supports:
/// - GET /health
/// - GET /next (long-poll commands: search, play, playpause, next, prev, seek)
/// - POST /results (track search results from Spotify Web)
/// - POST /state (live Spotify Web playback state so Instagram Reels / LoL never hijack the widget)
/// </summary>
public sealed class LocalSearchBridgeService : IDisposable
{
    public const int Port = 47621;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<BridgeCommand> _queue = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<IReadOnlyList<SearchResultItem>>> _pendingSearches = new();
    private readonly object _waiterLock = new();
    private TaskCompletionSource<bool> _signal = CreateSignal();
    private TcpListener? _listener;
    private long _nextCommandId;
    private DateTime _lastClientSeenUtc = DateTime.MinValue;
    private DateTime _lastSpotifyStateUtc = DateTime.MinValue;
    private MediaState? _spotifyState;
    private string _lastControlDebug = string.Empty;
    private bool _disposed;

    public bool IsExtensionConnected => (DateTime.UtcNow - _lastClientSeenUtc).TotalSeconds < 35;

    public MediaState? CurrentSpotifyState =>
        _spotifyState is not null && (DateTime.UtcNow - _lastSpotifyStateUtc).TotalSeconds < 15
            ? _spotifyState
            : null;

    public event Action<MediaState?>? SpotifyStateChanged;

    public void Start()
    {
        if (_disposed) return;

        try
        {
            _listener = new TcpListener(IPAddress.Loopback, Port);
            _listener.Start();
            _ = AcceptLoopAsync(_cts.Token);
        }
        catch
        {
            // Port might already be in use
        }
    }

    public async Task<SearchResponse> SearchTracksAsync(string query, CancellationToken ct)
    {
        string trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return new SearchResponse(IsExtensionConnected, []);

        if (!IsExtensionConnected)
            return new SearchResponse(false, [], "Extensão do navegador não conectada");

        var tcs = new TaskCompletionSource<IReadOnlyList<SearchResultItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id = Interlocked.Increment(ref _nextCommandId);
        _pendingSearches[id] = tcs;

        EnqueueCommand(new BridgeCommand(id, "search", trimmed, string.Empty, 0, string.Empty, 0, 0, DateTime.UtcNow));

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        linkedCts.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            var items = await tcs.Task.WaitAsync(linkedCts.Token);
            return new SearchResponse(true, items);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new SearchResponse(IsExtensionConnected, []);
        }
        catch (OperationCanceledException)
        {
            return new SearchResponse(IsExtensionConnected, [], "Abra o Spotify Web em uma aba do navegador");
        }
        finally
        {
            _pendingSearches.TryRemove(id, out _);
        }
    }

    public bool PlayTrack(SearchResultItem item)
    {
        if (!IsExtensionConnected)
            return false;

        long id = Interlocked.Increment(ref _nextCommandId);
        EnqueueCommand(new BridgeCommand(id, "play", string.Empty, item.TrackHref, item.Index, item.Title, 0, 0, DateTime.UtcNow));
        return true;
    }

    public bool SendPlaybackCommand(string type, double seekRatio = 0)
    {
        if (!IsExtensionConnected)
            return false;

        long id = Interlocked.Increment(ref _nextCommandId);
        EnqueueCommand(new BridgeCommand(id, type, string.Empty, string.Empty, 0, string.Empty, Math.Clamp(seekRatio, 0, 1), 0, DateTime.UtcNow));
        return true;
    }

    public bool SendVolumeCommand(float volumeLevel)
    {
        if (!IsExtensionConnected)
            return false;

        long id = Interlocked.Increment(ref _nextCommandId);
        EnqueueCommand(new BridgeCommand(id, "volume", string.Empty, string.Empty, 0, string.Empty, 0, Math.Clamp(volumeLevel, 0f, 1f), DateTime.UtcNow));
        return true;
    }

    public bool SendMuteToggleCommand()
    {
        if (!IsExtensionConnected)
            return false;

        long id = Interlocked.Increment(ref _nextCommandId);
        EnqueueCommand(new BridgeCommand(id, "mute", string.Empty, string.Empty, 0, string.Empty, 0, 0, DateTime.UtcNow));
        return true;
    }

    private void EnqueueCommand(BridgeCommand command)
    {
        if (command.Type is "search" or "volume")
        {
            var preserved = new List<BridgeCommand>();
            while (_queue.TryDequeue(out var existing))
            {
                if (existing.Type != command.Type)
                    preserved.Add(existing);
            }
            foreach (var p in preserved)
                _queue.Enqueue(p);
        }

        _queue.Enqueue(command);

        lock (_waiterLock)
        {
            _signal.TrySetResult(true);
            _signal = CreateSignal();
        }
    }

    private static TaskCompletionSource<bool> CreateSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = HandleClientAsync(client, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(250, ct);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 8000;
                client.SendTimeout = 5000;

                using var stream = client.GetStream();
                var req = await ReadHttpRequestAsync(stream, ct);
                if (req is null)
                    return;

                if (req.Method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(stream, "204 No Content", "application/json", string.Empty, ct);
                    return;
                }

                if (req.Path.StartsWith("/health", StringComparison.OrdinalIgnoreCase))
                {
                    MarkClientAlive();
                    await WriteResponseAsync(stream, "200 OK", "application/json", "{\"ok\":true}", ct);
                    return;
                }

                if (req.Path.StartsWith("/debug-status", StringComparison.OrdinalIgnoreCase))
                {
                    string statusJson = JsonSerializer.Serialize(new
                    {
                        extensionConnected = IsExtensionConnected,
                        lastClientAgeSec = Math.Round((DateTime.UtcNow - _lastClientSeenUtc).TotalSeconds, 1),
                        lastStateAgeSec = Math.Round((DateTime.UtcNow - _lastSpotifyStateUtc).TotalSeconds, 1),
                        hasSpotifyState = CurrentSpotifyState is not null,
                        title = _spotifyState?.Title,
                        artist = _spotifyState?.Artist,
                        isPlaying = _spotifyState?.IsPlaying,
                        isShuffle = _spotifyState?.IsShuffle,
                        repeatMode = _spotifyState?.RepeatMode,
                        hasVolume = _spotifyState?.HasSpotifyVolume,
                        volume = _spotifyState?.SpotifyVolume,
                        isMuted = _spotifyState?.IsSpotifyMuted,
                        lastControlDebug = _lastControlDebug
                    });
                    await WriteResponseAsync(stream, "200 OK", "application/json", statusJson, ct);
                    return;
                }

                if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    req.Path.StartsWith("/control-log", StringComparison.OrdinalIgnoreCase))
                {
                    MarkClientAlive();
                    _lastControlDebug = req.Body;
                    try
                    {
                        string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MediaIsland");
                        Directory.CreateDirectory(logDir);
                        File.AppendAllText(Path.Combine(logDir, "search-debug.log"), $"[{DateTime.Now:HH:mm:ss}] CTRL {req.Body}\n");
                    }
                    catch { }
                    await WriteResponseAsync(stream, "200 OK", "application/json", "{\"ok\":true}", ct);
                    return;
                }

                if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    req.Path.StartsWith("/results", StringComparison.OrdinalIgnoreCase))
                {
                    MarkClientAlive();
                    HandleResultsPost(req.Body);
                    await WriteResponseAsync(stream, "200 OK", "application/json", "{\"ok\":true}", ct);
                    return;
                }

                if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    req.Path.StartsWith("/state", StringComparison.OrdinalIgnoreCase))
                {
                    MarkClientAlive();
                    HandleStatePost(req.Body);
                    await WriteResponseAsync(stream, "200 OK", "application/json", "{\"ok\":true}", ct);
                    return;
                }

                if (req.Path.StartsWith("/next", StringComparison.OrdinalIgnoreCase))
                {
                    MarkClientAlive();

                    if (TryDequeueFresh(out var cmd))
                    {
                        await WriteCommandAsync(stream, cmd, ct);
                        return;
                    }

                    Task? waitTask = null;
                    bool hasImmediate = false;
                    lock (_waiterLock)
                    {
                        if (TryDequeueFresh(out cmd))
                            hasImmediate = true;
                        else
                            waitTask = _signal.Task;
                    }

                    if (hasImmediate)
                    {
                        await WriteCommandAsync(stream, cmd, ct);
                        return;
                    }

                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

                    try
                    {
                        if (waitTask is not null)
                            await waitTask.WaitAsync(timeoutCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        // Normal long-poll timeout
                    }

                    MarkClientAlive();

                    if (TryDequeueFresh(out cmd))
                        await WriteCommandAsync(stream, cmd, ct);
                    else
                        await WriteResponseAsync(stream, "204 No Content", "application/json", string.Empty, ct);

                    return;
                }

                await WriteResponseAsync(stream, "404 Not Found", "application/json", "{\"error\":\"not_found\"}", ct);
            }
            catch
            {
                // Ignore client disconnects
            }
        }
    }

    private void HandleResultsPost(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return;

        try
        {
            var payload = JsonSerializer.Deserialize<ResultsPayload>(body, JsonOptions);
            if (payload is null)
                return;

            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MediaIsland");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(
                    Path.Combine(logDir, "search-debug.log"),
                    $"[{DateTime.Now:HH:mm:ss}] id={payload.Id} items={payload.Items?.Count ?? 0} debug={payload.Debug}\n");
            }
            catch { }

            var items = payload.Items ?? [];
            if (_pendingSearches.TryRemove(payload.Id, out var tcs))
            {
                tcs.TrySetResult(items);
            }
        }
        catch { }
    }

    private void HandleStatePost(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return;

        try
        {
            var payload = JsonSerializer.Deserialize<SpotifyStatePayload>(body, JsonOptions);
            if (payload is null)
                return;

            if (!payload.HasTab)
            {
                _spotifyState = null;
                _lastSpotifyStateUtc = DateTime.MinValue;
                SpotifyStateChanged?.Invoke(null);
                return;
            }

            string title = string.IsNullOrWhiteSpace(payload.Title) ? "Spotify Web" : payload.Title.Trim();
            string artist = string.IsNullOrWhiteSpace(payload.Artist) ? "Pronto para tocar" : payload.Artist.Trim();
            string browserAppId = string.IsNullOrWhiteSpace(payload.Browser) ? "msedge" : payload.Browser.Trim();

            var duration = payload.DurationSec > 0 ? TimeSpan.FromSeconds(payload.DurationSec) : TimeSpan.Zero;
            var position = payload.PositionSec >= 0 ? TimeSpan.FromSeconds(payload.PositionSec) : TimeSpan.Zero;
            if (duration > TimeSpan.Zero && position > duration) position = duration;

            var state = new MediaState
            {
                HasSession = true,
                SessionKey = "spotify-web-bridge",
                Title = title,
                Artist = artist,
                SourceAppId = browserAppId,
                SourceDisplayName = "Spotify Web",
                IsPlaying = payload.IsPlaying,
                CanSkipNext = true,
                CanSkipPrevious = true,
                CanSeek = duration > TimeSpan.Zero,
                Position = position,
                Duration = duration,
                LastTimelineUpdateUtc = DateTime.UtcNow,
                PlaybackRate = 1.0,
                ThumbnailUrl = string.IsNullOrWhiteSpace(payload.ArtworkUrl) ? null : payload.ArtworkUrl.Trim(),
                IsFromSpotifyBridge = true,
                HasSpotifyVolume = payload.HasVolume,
                SpotifyVolume = (float)Math.Clamp(payload.Volume, 0.0, 1.0),
                IsSpotifyMuted = payload.IsMuted,
                IsShuffle = payload.IsShuffle,
                RepeatMode = string.IsNullOrWhiteSpace(payload.RepeatMode) ? "off" : payload.RepeatMode.Trim().ToLowerInvariant()
            };

            _spotifyState = state;
            _lastSpotifyStateUtc = DateTime.UtcNow;
            SpotifyStateChanged?.Invoke(state);
        }
        catch { }
    }

    private static Task WriteCommandAsync(NetworkStream stream, BridgeCommand cmd, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(new
        {
            id = cmd.Id,
            type = cmd.Type,
            query = cmd.Query,
            trackHref = cmd.TrackHref,
            index = cmd.Index,
            title = cmd.Title,
            seekRatio = cmd.SeekRatio,
            volumeLevel = cmd.VolumeLevel
        });
        return WriteResponseAsync(stream, "200 OK", "application/json", json, ct);
    }

    private sealed record HttpReq(string Method, string Path, string Body);

    private sealed class ResultsPayload
    {
        public long Id { get; set; }
        public List<SearchResultItem>? Items { get; set; }
        public string? Debug { get; set; }
    }

    private sealed class SpotifyStatePayload
    {
        public bool HasTab { get; set; }
        public bool IsPlaying { get; set; }
        public string? Title { get; set; }
        public string? Artist { get; set; }
        public string? ArtworkUrl { get; set; }
        public double PositionSec { get; set; }
        public double DurationSec { get; set; }
        public string? Browser { get; set; }
        public bool IsShuffle { get; set; }
        public string? RepeatMode { get; set; }
        public bool HasVolume { get; set; }
        public double Volume { get; set; } = 1.0;
        public bool IsMuted { get; set; }
    }

    private static async Task<HttpReq?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        byte[] buf = new byte[4096];
        int headerEndIndex = -1;

        while (headerEndIndex < 0 && ms.Length < 65536)
        {
            int read = await stream.ReadAsync(buf, ct);
            if (read <= 0)
                return null;

            ms.Write(buf, 0, read);
            headerEndIndex = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
        }

        if (headerEndIndex < 0)
            return null;

        byte[] raw = ms.GetBuffer();
        int totalLen = (int)ms.Length;
        string headerText = Encoding.ASCII.GetString(raw, 0, headerEndIndex);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
            return null;

        string[] requestParts = lines[0].Split(' ');
        if (requestParts.Length < 2)
            return null;

        string method = requestParts[0];
        string path = requestParts[1];

        int contentLength = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(lines[i]["Content-Length:".Length..].Trim(), out contentLength);
            }
        }

        contentLength = Math.Clamp(contentLength, 0, 512 * 1024);
        int bodyStart = headerEndIndex + 4;
        int bodyAlreadyRead = Math.Max(0, totalLen - bodyStart);

        string body = string.Empty;
        if (contentLength > 0)
        {
            byte[] bodyBytes = new byte[contentLength];
            int copied = Math.Min(bodyAlreadyRead, contentLength);
            if (copied > 0)
                Buffer.BlockCopy(raw, bodyStart, bodyBytes, 0, copied);

            int offset = copied;
            while (offset < contentLength)
            {
                int read = await stream.ReadAsync(bodyBytes.AsMemory(offset, contentLength - offset), ct);
                if (read <= 0) break;
                offset += read;
            }

            body = Encoding.UTF8.GetString(bodyBytes, 0, offset);
        }

        return new HttpReq(method, path, body);
    }

    private static int FindHeaderEnd(byte[] buffer, int length)
    {
        for (int i = 0; i <= length - 4; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private bool TryDequeueFresh(out BridgeCommand command)
    {
        while (_queue.TryDequeue(out var item))
        {
            if ((DateTime.UtcNow - item.CreatedUtc).TotalSeconds <= 15)
            {
                command = item;
                return true;
            }
        }

        command = default!;
        return false;
    }

    private void MarkClientAlive()
    {
        _lastClientSeenUtc = DateTime.UtcNow;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string status, string contentType, string body, CancellationToken ct)
    {
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        string header =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {contentType}; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            $"Access-Control-Allow-Origin: *\r\n" +
            $"Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
            $"Access-Control-Allow-Headers: Content-Type\r\n" +
            $"Cache-Control: no-store\r\n" +
            $"Connection: close\r\n\r\n";

        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct);
        if (bodyBytes.Length > 0)
            await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
        foreach (var kv in _pendingSearches)
            kv.Value.TrySetCanceled();
        _pendingSearches.Clear();
        _cts.Dispose();
    }
}
