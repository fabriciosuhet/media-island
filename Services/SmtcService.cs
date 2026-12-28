using System.IO;
using MediaIsland.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace MediaIsland.Services;

public sealed class SmtcService : IDisposable
{
    private sealed record TrackedSession(string Key, GlobalSystemMediaTransportControlsSession Session);

    private static readonly string[] IgnoredAppFragments =
    [
        "leagueclient",
        "riotclient",
        "valorant",
        "steamwebhelper",
        "epicgameslauncher",
        "battle.net",
        "overwolf"
    ];

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private string? _lockedSessionKey;
    private string _currentSessionKey = string.Empty;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private bool _disposed;

    public MediaState CurrentState { get; private set; } = MediaState.Empty;

    public event Action<MediaState>? StateChanged;

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            _manager.SessionsChanged += OnSessionsChanged;
            AttachBestSession();
            await RefreshStateAsync();
        }
        catch
        {
            PublishState(MediaState.Empty);
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachBestSession();
        _ = RefreshStateAsync();
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        AttachBestSession();
        _ = RefreshStateAsync();
    }

    private List<TrackedSession> GetTrackedSessions()
    {
        var result = new List<TrackedSession>();
        if (_manager is null || _disposed)
            return result;

        try
        {
            var rawSessions = _manager.GetSessions();
            if (rawSessions is null || rawSessions.Count == 0)
            {
                var single = _manager.GetCurrentSession();
                if (single is not null)
                    result.Add(new TrackedSession(BuildSessionKey(single.SourceAppUserModelId, 0), single));
                return result;
            }

            var perAppCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var session in rawSessions)
            {
                string appId = session.SourceAppUserModelId ?? string.Empty;
                if (IsIgnoredApp(appId))
                    continue;

                perAppCounts.TryGetValue(appId, out int count);
                perAppCounts[appId] = count + 1;
                result.Add(new TrackedSession(BuildSessionKey(appId, count), session));
            }
        }
        catch
        {
            // Ignore transient WinRT enumeration errors
        }

        return result;
    }

    private static bool IsIgnoredApp(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return false;

        foreach (string fragment in IgnoredAppFragments)
        {
            if (appId.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string BuildSessionKey(string? appId, int occurrenceIndex)
        => $"{appId ?? "unknown"}#{occurrenceIndex}";

    private void AttachBestSession()
    {
        if (_manager is null || _disposed)
            return;

        var tracked = GetTrackedSessions();
        TrackedSession? chosen = null;

        try
        {
            // 1. Respect user's explicitly chosen session while it is still open
            if (!string.IsNullOrEmpty(_lockedSessionKey))
            {
                chosen = tracked.FirstOrDefault(t => string.Equals(t.Key, _lockedSessionKey, StringComparison.OrdinalIgnoreCase));
                if (chosen is null)
                    _lockedSessionKey = null; // Closed — unlock and pick automatically
            }

            // 2. Otherwise prefer Windows' current session if actively playing, or any playing session
            if (chosen is null)
            {
                var current = _manager.GetCurrentSession();
                if (current is not null && current.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    chosen = tracked.FirstOrDefault(t => ReferenceEquals(t.Session, current))
                             ?? tracked.FirstOrDefault(t => string.Equals(t.Session.SourceAppUserModelId, current.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase));
                }

                chosen ??= tracked.FirstOrDefault(t => t.Session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);

                if (chosen is null && current is not null)
                {
                    chosen = tracked.FirstOrDefault(t => ReferenceEquals(t.Session, current))
                             ?? tracked.FirstOrDefault(t => string.Equals(t.Session.SourceAppUserModelId, current.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase));
                }

                chosen ??= tracked.FirstOrDefault();
            }
        }
        catch
        {
            chosen = tracked.FirstOrDefault();
        }

        SetAttachedSession(chosen);
    }

    private void SetAttachedSession(TrackedSession? chosen)
    {
        if (chosen is not null && ReferenceEquals(chosen.Session, _currentSession))
        {
            _currentSessionKey = chosen.Key;
            return;
        }

        DetachCurrentSession();
        _currentSession = chosen?.Session;
        _currentSessionKey = chosen?.Key ?? string.Empty;

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += OnSessionPropertyChanged;
            _currentSession.PlaybackInfoChanged += OnSessionPlaybackChanged;
            _currentSession.TimelinePropertiesChanged += OnSessionTimelineChanged;
        }
    }

    public async Task SelectSessionAsync(string sessionKey)
    {
        if (_disposed || string.IsNullOrWhiteSpace(sessionKey))
            return;

        var tracked = GetTrackedSessions();
        var match = tracked.FirstOrDefault(t => string.Equals(t.Key, sessionKey, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return;

        _lockedSessionKey = match.Key;
        SetAttachedSession(match);
        await RefreshStateAsync();
    }

    public async Task<MediaSessionInfo?> CycleNextSessionAsync()
    {
        if (_disposed)
            return null;

        var tracked = GetTrackedSessions();
        if (tracked.Count <= 1)
            return null;

        int currentIdx = tracked.FindIndex(t => string.Equals(t.Key, _currentSessionKey, StringComparison.OrdinalIgnoreCase));
        int nextIdx = (currentIdx + 1) % tracked.Count;
        var next = tracked[nextIdx];

        _lockedSessionKey = next.Key;
        SetAttachedSession(next);
        await RefreshStateAsync();

        return CurrentState.AvailableSessions.FirstOrDefault(s => s.IsSelected);
    }

    private void DetachCurrentSession()
    {
        if (_currentSession is null)
            return;

        try
        {
            _currentSession.MediaPropertiesChanged -= OnSessionPropertyChanged;
            _currentSession.PlaybackInfoChanged -= OnSessionPlaybackChanged;
            _currentSession.TimelinePropertiesChanged -= OnSessionTimelineChanged;
        }
        catch
        {
            // Session might already be gone
        }

        _currentSession = null;
        _currentSessionKey = string.Empty;
    }

    private void OnSessionPropertyChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        => _ = RefreshStateAsync();

    private void OnSessionPlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        => _ = RefreshStateAsync();

    private void OnSessionTimelineChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
        => _ = RefreshStateAsync();

    public async Task RefreshStateAsync()
    {
        if (_disposed)
            return;

        await _refreshLock.WaitAsync();
        try
        {
            var tracked = GetTrackedSessions();
            if (_currentSession is null && tracked.Count > 0)
            {
                AttachBestSession();
            }

            var session = _currentSession;
            if (session is null)
            {
                PublishState(MediaState.Empty);
                return;
            }

            // Build summaries for all available sessions so the user can switch players cleanly
            var summaries = new List<MediaSessionInfo>(tracked.Count);
            int selectedIndex = 0;

            for (int i = 0; i < tracked.Count; i++)
            {
                var item = tracked[i];
                bool isSelected = string.Equals(item.Key, _currentSessionKey, StringComparison.OrdinalIgnoreCase)
                                  || ReferenceEquals(item.Session, session);
                if (isSelected)
                    selectedIndex = i;

                string itemAppId = item.Session.SourceAppUserModelId ?? string.Empty;
                string itemSource = FormatSourceName(itemAppId);
                string itemTitle = itemSource;
                string itemArtist = string.Empty;
                bool itemPlaying = false;

                try
                {
                    itemPlaying = item.Session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    var itemProps = await item.Session.TryGetMediaPropertiesAsync();
                    if (!string.IsNullOrWhiteSpace(itemProps?.Title))
                        itemTitle = itemProps.Title.Trim();
                    if (!string.IsNullOrWhiteSpace(itemProps?.Artist))
                        itemArtist = itemProps.Artist.Trim();
                }
                catch
                {
                    // Keep fallback metadata for transient session
                }

                summaries.Add(new MediaSessionInfo(
                    item.Key,
                    itemAppId,
                    itemSource,
                    itemTitle,
                    itemArtist,
                    itemPlaying,
                    isSelected));
            }

            GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
            try
            {
                props = await session.TryGetMediaPropertiesAsync();
            }
            catch
            {
                // Transient COM exception when switching tracks/tabs
            }

            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var controls = playback?.Controls;

            string appId = session.SourceAppUserModelId ?? string.Empty;
            string sourceName = FormatSourceName(appId);

            byte[]? thumbBytes = null;
            if (props?.Thumbnail is not null)
            {
                thumbBytes = await ReadThumbnailAsync(props.Thumbnail);
            }

            TimeSpan start = timeline?.StartTime ?? TimeSpan.Zero;
            TimeSpan end = timeline?.EndTime ?? TimeSpan.Zero;
            TimeSpan duration = end > start ? end - start : TimeSpan.Zero;
            TimeSpan position = timeline is not null ? timeline.Position - start : TimeSpan.Zero;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            if (duration > TimeSpan.Zero && position > duration) position = duration;

            DateTime lastUpdatedUtc = timeline?.LastUpdatedTime is DateTimeOffset dto && dto.Year > 2000
                ? dto.UtcDateTime
                : DateTime.UtcNow;

            string title = string.IsNullOrWhiteSpace(props?.Title) ? "Sem título" : props.Title.Trim();
            string artist = string.IsNullOrWhiteSpace(props?.Artist)
                ? (string.IsNullOrWhiteSpace(props?.AlbumTitle) ? sourceName : props.AlbumTitle.Trim())
                : props.Artist.Trim();

            var state = new MediaState
            {
                HasSession = true,
                SessionKey = _currentSessionKey,
                Title = title,
                Artist = artist,
                Album = props?.AlbumTitle?.Trim() ?? string.Empty,
                SourceAppId = appId,
                SourceDisplayName = sourceName,
                IsPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                CanSkipNext = controls?.IsNextEnabled ?? true,
                CanSkipPrevious = controls?.IsPreviousEnabled ?? true,
                CanSeek = (controls?.IsPlaybackPositionEnabled ?? false) && duration > TimeSpan.Zero,
                Position = position,
                Duration = duration,
                LastTimelineUpdateUtc = lastUpdatedUtc,
                PlaybackRate = playback?.PlaybackRate ?? 1.0,
                ThumbnailBytes = thumbBytes,
                AvailableSessions = summaries,
                SelectedSessionIndex = selectedIndex
            };

            PublishState(state);
        }
        catch
        {
            // Ignore transient session errors
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task TogglePlayPauseAsync()
    {
        if (_currentSession is null) return;
        try
        {
            await _currentSession.TryTogglePlayPauseAsync();
        }
        catch { }
    }

    public async Task SkipNextAsync()
    {
        if (_currentSession is null) return;
        try
        {
            await _currentSession.TrySkipNextAsync();
        }
        catch { }
    }

    public async Task SkipPreviousAsync()
    {
        if (_currentSession is null) return;
        try
        {
            await _currentSession.TrySkipPreviousAsync();
        }
        catch { }
    }

    public async Task SeekAsync(TimeSpan targetPosition)
    {
        if (_currentSession is null) return;
        try
        {
            var timeline = _currentSession.GetTimelineProperties();
            TimeSpan start = timeline?.StartTime ?? TimeSpan.Zero;
            TimeSpan absoluteTarget = start + targetPosition;
            await _currentSession.TryChangePlaybackPositionAsync(absoluteTarget.Ticks);
            await RefreshStateAsync();
        }
        catch { }
    }

    private static async Task<byte[]?> ReadThumbnailAsync(IRandomAccessStreamReference thumbnailRef)
    {
        try
        {
            using var stream = await thumbnailRef.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 8 * 1024 * 1024)
                return null;

            using var netStream = stream.AsStreamForRead();
            using var ms = new MemoryStream((int)stream.Size);
            await netStream.CopyToAsync(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    public static string FormatSourceName(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return "Mídia";

        string lower = appId.ToLowerInvariant();
        if (lower.Contains("chrome")) return "Chrome";
        if (lower.Contains("msedge") || lower.Contains("edge")) return "Edge";
        if (lower.Contains("brave")) return "Brave";
        if (lower.Contains("firefox") || lower.Contains("308046b0af4a39cb")) return "Firefox";
        if (lower.Contains("opera")) return "Opera";
        if (lower.Contains("vivaldi")) return "Vivaldi";
        if (lower.Contains("zen")) return "Zen";
        if (lower.Contains("arc")) return "Arc";
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("vlc")) return "VLC";
        if (lower.Contains("discord")) return "Discord";
        if (lower.Contains("tidal")) return "TIDAL";
        if (lower.Contains("applemusic") || lower.Contains("itunes")) return "Apple Music";
        if (lower.Contains("deezer")) return "Deezer";

        string clean = appId;
        int bangIndex = clean.IndexOf('!');
        if (bangIndex > 0) clean = clean[..bangIndex];
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^4];
        int lastDot = clean.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < clean.Length - 1)
            clean = clean[(lastDot + 1)..];

        return string.IsNullOrWhiteSpace(clean) ? "Mídia" : char.ToUpperInvariant(clean[0]) + clean[1..];
    }

    private void PublishState(MediaState state)
    {
        CurrentState = state;
        StateChanged?.Invoke(state);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachCurrentSession();
        if (_manager is not null)
        {
            try
            {
                _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
                _manager.SessionsChanged -= OnSessionsChanged;
            }
            catch { }
        }
        _refreshLock.Dispose();
    }
}
