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

    public double Seconds { get; set; }
    public bool SizeEstimated { get; set; }
    public bool Checked { get; set; }
    /// <summary>Vérifiée et assez longue pour être un vrai épisode (pas une pub).</summary>
    public bool LooksReal => Checked && (Seconds >= 60 || Seconds <= 0 && Size > 15_000_000);

    public string Label => (Kind switch { MediaKind.Hls => "HLS", MediaKind.Dash => "DASH", _ => "MP4" })
                           + (Height > 0 ? $" {Height}p" : "")
                           + (Seconds > 0 ? $" • {(int)(Seconds / 60)}:{(int)(Seconds % 60):00}" : "")
                           + (Size > 0 ? $" • {(SizeEstimated ? "≈" : "")}{(Size >= 1_073_741_824 ? $"{Size / 1073741824.0:0.0} Go" : $"{Size / 1048576.0:0} Mo")}" : "")
                           + (Checked ? (Seconds > 0 && Seconds < 60 ? " • pub ?" : " ✓") : " • vérification…");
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
