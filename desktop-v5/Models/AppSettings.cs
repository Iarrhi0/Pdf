using System;
using System.Collections.Generic;
using System.IO;

namespace ChapterSearchPdf.Models;

public sealed class FavoriteItem
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
}

public enum EndOfQueueAction { Nothing, OpenFolder, CloseApp, ShutdownPc }

public enum OutputFormat { Pdf, Cbz, Epub }

public sealed class AppSettings
{
    public string DownloadFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Chapter Search PDF");
    public bool FolderPerSeries { get; set; } = true;
    public string FileNameTemplate { get; set; } = "{serie} - {chapitre}";
    public bool SkipExisting { get; set; } = true;

    public int MaxParallel { get; set; } = 4;
    public int RendererCount { get; set; } = 3;
    /// <summary>Limite de vitesse globale en Ko/s (0 = illimitée).</summary>
    public int SpeedLimitKBps { get; set; } = 0;
    public int AutoRetry { get; set; } = 2;
    public int MinValidPages { get; set; } = 2;
    public bool StartPaused { get; set; } = false;

    public int JpegQuality { get; set; } = 91;
    /// <summary>Largeur max des pages en pixels (0 = taille d'origine).</summary>
    public int MaxPageWidth { get; set; } = 0;
    public bool Grayscale { get; set; } = false;
    /// <summary>Format des fichiers produits (PDF par défaut, CBZ/EPUB en option).</summary>
    public OutputFormat Format { get; set; } = OutputFormat.Pdf;

    /// <summary>Vérification des séries suivies toutes les N heures (0 = manuelle).</summary>
    public int FollowCheckHours { get; set; } = 6;
    /// <summary>Télécharger automatiquement les nouveaux chapitres des séries nouvellement suivies.</summary>
    public bool FollowAutoDownload { get; set; } = false;
    public string SourcesUpdateUrl { get; set; } = "https://raw.githubusercontent.com/Iarrhi0/Pdf/desktop-v5/desktop-v5/Assets/sources.json";

    public bool NotifyEachChapter { get; set; } = true;
    public bool SoundWhenQueueDone { get; set; } = true;
    public bool MinimizeToTray { get; set; } = false;
    public bool BlockAds { get; set; } = true;

    public string HomeUrl { get; set; } = "";
    public List<FavoriteItem> Favorites { get; set; } = new();
    public List<string> History { get; set; } = new();

    public int WindowWidth { get; set; } = 1500;
    public int WindowHeight { get; set; } = 900;
    public bool WindowMaximized { get; set; }
    public int SplitterDistance { get; set; } = 0;

    /// <summary>Action de fin de file (non sauvegardée pour « Éteindre le PC »).</summary>
    public EndOfQueueAction EndAction { get; set; } = EndOfQueueAction.Nothing;

    public void Normalize()
    {
        MaxParallel = Math.Clamp(MaxParallel, 1, 10);
        RendererCount = Math.Clamp(RendererCount, 1, 3);
        SpeedLimitKBps = Math.Clamp(SpeedLimitKBps, 0, 1_000_000);
        AutoRetry = Math.Clamp(AutoRetry, 0, 5);
        MinValidPages = Math.Clamp(MinValidPages, 1, 20);
        JpegQuality = Math.Clamp(JpegQuality, 40, 100);
        FollowCheckHours = Math.Clamp(FollowCheckHours, 0, 168);
        if (!Enum.IsDefined(Format)) Format = OutputFormat.Pdf;
        MaxPageWidth = MaxPageWidth <= 0 ? 0 : Math.Clamp(MaxPageWidth, 600, 4000);
        if (string.IsNullOrWhiteSpace(FileNameTemplate)) FileNameTemplate = "{serie} - {chapitre}";
        if (string.IsNullOrWhiteSpace(DownloadFolder))
            DownloadFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Chapter Search PDF");
        Favorites ??= new();
        History ??= new();
    }
}
