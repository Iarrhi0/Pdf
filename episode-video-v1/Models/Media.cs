using System;

namespace EpisodeSearchVideo.Models;

/// <summary>Flux vidéo détecté sur une page.</summary>
public sealed class MediaInfo
{
    public string Url { get; set; } = "";
    public MediaKind Kind { get; set; }
    public string Referer { get; set; } = "";
    public string PageUrl { get; set; } = "";
    public int Height { get; set; }
    public long Size { get; set; }
    public DateTime FoundAt { get; set; } = DateTime.Now;

    public string Label => (Kind switch { MediaKind.Hls => "HLS", MediaKind.Dash => "DASH", _ => "MP4" })
                           + (Height > 0 ? $" {Height}p" : "") + (Size > 0 ? $" • {Size / 1048576.0:0} Mo" : "");
}

/// <summary>Épisode trouvé sur la page d'une série.</summary>
public sealed class EpisodeItem
{
    public double Number { get; set; }
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Series { get; set; } = "";
    /// <summary>Épisode sans lien (bouton) : « groupe:index » à cliquer sur la page.</summary>
    public string ClickRef { get; set; } = "";
    public string Group { get; set; } = "";
}

public sealed class SearchHit
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Image { get; set; } = "";
    public string Site { get; set; } = "";
    public int Score { get; set; }
}
