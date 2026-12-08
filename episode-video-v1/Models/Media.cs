using System;
using System.Collections.Generic;
using System.Linq;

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

    /// <summary>Qualités proposées par le flux HLS (hauteur, débit).</summary>
    public List<(int H, long Bw)> Variants { get; } = new();

    /// <summary>Étiquette pour la qualité choisie : taille réelle de la version qui sera téléchargée.</summary>
    public string LabelFor(int quality)
    {
        (int H, long Bw)[] vs;
        lock (Variants) vs = Variants.ToArray();
        if (quality <= 0 || vs.Length == 0 || Seconds <= 0) return Label;
        var pick = vs.Where(v => v.H > 0 && v.H <= quality).OrderByDescending(v => v.H).ThenByDescending(v => v.Bw).Select(v => ((int H, long Bw)?)v).FirstOrDefault()
                   ?? vs.OrderBy(v => v.H == 0 ? int.MaxValue : v.H).ThenBy(v => v.Bw).First();
        long size = (long)(pick.Bw / 8.0 * Seconds);
        string s = $"HLS {(pick.H > 0 ? pick.H + "p" : "")} • {(int)(Seconds / 60)}:{(int)(Seconds % 60):00} • ≈{size / 1048576.0:0} Mo";
        if (pick.H > quality + 40) s += quality == 240 ? $" → réduit en 240p (≈{EstimateReduced(240, Seconds) / 1048576.0:0} Mo)" : $" (le site n'a pas de {quality}p : plus petite qualité proposée)";
        return s + (Checked ? (Seconds < 60 ? " • pub ?" : " ✓") : "");
    }

    /// <summary>Taille d'une vidéo réencodée (H.264 CRF 28 + AAC 96 kb/s) à cette hauteur.</summary>
    public static long EstimateReduced(int height, double seconds)
    {
        double kbps = height <= 240 ? 220 : height <= 360 ? 270 : height <= 480 ? 420 : height <= 720 ? 800 : 1500;
        return (long)((kbps + 96) * 1000 / 8 * seconds);
    }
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
