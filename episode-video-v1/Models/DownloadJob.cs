using System.Collections.Generic;
using System;
using System.Threading;

namespace EpisodeSearchVideo.Models;

public enum MediaKind { Unknown, Direct, Hls, Dash, YtDlp }

public sealed class DownloadJob
{
    public int Id { get; set; }
    public string Series { get; set; } = "Vidéos";
    public string Title { get; set; } = "Vidéo";
    public double? Number { get; set; }
    /// <summary>Page de l'épisode (ou lien direct).</summary>
    public string Url { get; set; } = "";
    /// <summary>Flux vidéo trouvé (MP4 / m3u8 / mpd) — vide = à rechercher sur la page.</summary>
    public string MediaUrl { get; set; } = "";
    public MediaKind Kind { get; set; }
    public string Referer { get; set; } = "";
    /// <summary>Autres flux vus sur la page : le plus long est choisi (évite les pubs).</summary>
    public System.Collections.Generic.List<string> Alternates { get; set; } = new();
    /// <summary>Épisode sans lien : « groupe:index » du bouton à cliquer sur la page.</summary>
    public string ClickRef { get; set; } = "";
    /// <summary>Source (onglet lecteur) à essayer au prochain passage ; -1 = automatique.</summary>
    public int ServerTry { get; set; } = -1;
    public int LastServer { get; set; }
    /// <summary>Source des morceaux déjà présents dans le dossier de travail (-1 = inconnue).</summary>
    public int WorkSource { get; set; } = -1;
    /// <summary>Flux reconnus comme appartenant à un autre épisode (pour ce job seulement).</summary>
    public HashSet<string> BadMedia { get; } = new();
    public string ServerName { get; set; } = "";
    /// <summary>Qualité voulue (hauteur en pixels, 0 = meilleure).</summary>
    public int Quality { get; set; }
    public string QualityLabel { get; set; } = "";
    public JobState State { get; set; }
    public JobState ResumeState { get; set; } = JobState.Download;
    public string Phase { get; set; } = "En attente";
    public string Error { get; set; } = "";
    public long ReceivedBytes { get; set; }
    public long TotalBytes { get; set; }
    public int Segments { get; set; }
    public int SegmentsDone { get; set; }
    public int Connections { get; set; }
    public string Target { get; set; } = "";
    public double SpeedBps { get; set; }
    public int AutoRetries { get; set; }
    /// <summary>VOSTFR introuvable → déjà essayé en VF (ou l'inverse).</summary>
    public bool LangTried { get; set; }
    public double Order { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.Now;
    public DateTime? FinishedAt { get; set; }
    public CancellationTokenSource Cancellation { get; set; } = new();
    public AsyncPauseGate PauseGate { get; } = new();
    public int Generation { get; set; }

    public double Progress
    {
        get
        {
            if (TotalBytes > 0) return Math.Clamp((double)ReceivedBytes / TotalBytes, 0, 1);
            if (Segments > 0) return Math.Clamp((double)SegmentsDone / Segments, 0, 1);
            return 0;
        }
    }

    public TimeSpan? Eta
    {
        get
        {
            if (State != JobState.Download || SpeedBps < 1024) return null;
            if (TotalBytes > 0) return TimeSpan.FromSeconds(Math.Max(0, TotalBytes - ReceivedBytes) / SpeedBps);
            if (Segments > 0 && SegmentsDone > 0)
            {
                double perSeg = (double)ReceivedBytes / SegmentsDone;
                return TimeSpan.FromSeconds(perSeg * (Segments - SegmentsDone) / SpeedBps);
            }
            return null;
        }
    }

    public string DisplayName => Series + " • " + Title;
}
