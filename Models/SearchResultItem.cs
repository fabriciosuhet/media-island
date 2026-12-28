namespace MediaIsland.Models;

public sealed class SearchResultItem
{
    public int Index { get; set; }
    public string TrackHref { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string ArtworkUrl { get; set; } = string.Empty;
}
