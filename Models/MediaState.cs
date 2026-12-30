namespace MediaIsland.Models;

public sealed record MediaSessionInfo(
    string Key,
    string SourceAppId,
    string SourceDisplayName,
    string Title,
    string Artist,
    bool IsPlaying,
    bool IsSelected);

public sealed class MediaState
{
    public bool HasSession { get; init; }
    public string SessionKey { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string Album { get; init; } = string.Empty;
    public string SourceAppId { get; init; } = string.Empty;
    public string SourceDisplayName { get; init; } = string.Empty;
    public bool IsPlaying { get; init; }
    public bool CanSkipNext { get; init; } = true;
    public bool CanSkipPrevious { get; init; } = true;
    public bool CanSeek { get; init; }
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }
    public DateTime LastTimelineUpdateUtc { get; init; } = DateTime.UtcNow;
    public double PlaybackRate { get; init; } = 1.0;
    public byte[]? ThumbnailBytes { get; init; }
    public string? ThumbnailUrl { get; init; }
    public bool IsFromSpotifyBridge { get; init; }
    public bool HasSpotifyVolume { get; init; }
    public float SpotifyVolume { get; init; } = 1f;
    public bool IsSpotifyMuted { get; init; }
    public bool IsShuffle { get; init; }
    public string RepeatMode { get; init; } = "off"; // "off", "all", "one"
    public IReadOnlyList<MediaSessionInfo> AvailableSessions { get; init; } = [];
    public int SelectedSessionIndex { get; init; }

    public TimeSpan EstimatedPosition
    {
        get
        {
            if (Duration <= TimeSpan.Zero)
                return TimeSpan.Zero;

            if (!IsPlaying)
                return ClampPosition(Position, Duration);

            var elapsed = DateTime.UtcNow - LastTimelineUpdateUtc;
            if (elapsed < TimeSpan.Zero)
                elapsed = TimeSpan.Zero;

            var rate = PlaybackRate > 0 ? PlaybackRate : 1.0;
            var estimated = Position + TimeSpan.FromSeconds(elapsed.TotalSeconds * rate);
            return ClampPosition(estimated, Duration);
        }
    }

    private static TimeSpan ClampPosition(TimeSpan pos, TimeSpan max)
    {
        if (pos < TimeSpan.Zero) return TimeSpan.Zero;
        if (pos > max) return max;
        return pos;
    }

    public static MediaState Empty { get; } = new()
    {
        HasSession = false,
        Title = "Nenhuma mídia tocando",
        Artist = "Reproduza algo no navegador",
        SourceDisplayName = "Aguardando",
        AvailableSessions = []
    };
}
