using System;
using System.Threading;

namespace ChapterSearchPdf.Models;

public sealed class DownloadJob
{
    public int Id { get; set; }
    public string Series { get; set; } = "Série";
    /// <summary>true = nom de série deviné (ajout par lot) : le nom détecté sur la page le remplace.</summary>
    public bool SeriesGuessed { get; set; }
    public string Title { get; set; } = "Chapitre";
    public double? Number { get; set; }
    public string Url { get; set; } = "";
    public string SeriesUrl { get; set; } = "";
    public JobState State { get; set; }
    /// <summary>État à restaurer quand une tâche active est reprise.</summary>
    public JobState ResumeState { get; set; } = JobState.Download;
    public string Phase { get; set; } = "En attente";
    public string Error { get; set; } = "";
    public int Page { get; set; }
    public int Pages { get; set; }
    public int ValidPages { get; set; }
    public int SkippedPages { get; set; }
    public int CachedPages { get; set; }
    public string Target { get; set; } = "";
    public double SpeedMbps { get; set; }
    public double PagesPerSecond { get; set; }
    public long BytesDownloaded { get; set; }
    public int AutoRetries { get; set; }
    public double Order { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.Now;
    public DateTime? FinishedAt { get; set; }
    public CancellationTokenSource Cancellation { get; set; } = new CancellationTokenSource();
    public AsyncPauseGate PauseGate { get; } = new AsyncPauseGate();
    public int Generation { get; set; }

    public double Progress => Pages > 0 ? Math.Clamp((double)Page / Pages, 0, 1) : 0;

    public TimeSpan? Eta
    {
        get
        {
            if (State != JobState.Download || PagesPerSecond <= 0.01 || Pages <= 0) return null;
            return TimeSpan.FromSeconds(Math.Max(0, Pages - Page) / PagesPerSecond);
        }
    }

    public string DisplayName => Series + " • " + Title;
}
